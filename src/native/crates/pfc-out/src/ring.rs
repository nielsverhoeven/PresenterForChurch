// SPDX-License-Identifier: GPL-3.0-only
//! Ring output workers: compose, convert and publish into a shared-memory ring.
//!
//! One thread per ring. It owns a compositor for the output's profile and size, waits for
//! the next deadline on the rational frame grid (`Pacer`), applies a newly arrived scene,
//! and publishes **every** grid frame: a still image is re-sent each frame period so that
//! NDI decoders never fall to black. The conversion to UYVY/UYVA is cached and repeated
//! only when the composite changed.

use crate::{render_ctx, report_warnings, Event, EventSink, SceneCmd, State};
use pfc_core::clock::ticks_to_duration;
use pfc_core::color::{convert_frame, PixelFormat};
use pfc_core::{Clock, FrameRate, MonotonicUtcClock, Pacer};
use pfc_render::{Compositor, CpuCompositor, FrameRef, Profile, Resources};
use pfc_shm::{Layout, Writer, FOURCC_BGRA};
use std::io;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::mpsc::{self, Receiver, Sender};
use std::sync::Arc;
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

/// The preview ring is written at most this often.
pub const PREVIEW_MAX_FPS: u32 = 10;
const STATUS_INTERVAL: Duration = Duration::from_secs(1);
/// Before a deadline the worker stops listening for scenes and lets the pacer wait precisely.
const WAKE_GUARD: Duration = Duration::from_millis(2);

/// The part before a grid deadline that is busy-waited instead of slept. The grid position (and so the timecode) comes from the
/// deadline, not from when the thread woke up, so this only decides how late within the frame period a frame is published; it
/// was 1.5 ms, which at 30 fps cost about 4 % of a core per output while nothing changed. The preview ring has no precise
/// deadline at all and sleeps right up to it.
const NDI_SPIN_MARGIN: Duration = Duration::from_micros(500);

/// Which ring format an output writes.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum RingKind {
    /// UYVY (opaque) or UYVA (straight alpha) for `Pfc.NdiGateway`.
    Ndi { alpha: bool },
    /// BGRA8 for the operator preview.
    Preview,
}

#[derive(Clone, Debug)]
pub struct RingConfig {
    pub id: String,
    pub profile: Profile,
    pub width: u32,
    pub height: u32,
    pub fps: FrameRate,
    pub path: PathBuf,
    pub kind: RingKind,
    pub slots: u32,
}

/// Live counters of a ring worker (for diagnostics and tests).
#[derive(Debug, Default)]
pub struct RingCounters {
    /// Frames published into the ring.
    pub published: AtomicU64,
    /// Payload copies into a slot (a slot that already holds the composite is not rewritten).
    pub copies: AtomicU64,
    /// Colour conversions of a composite.
    pub conversions: AtomicU64,
    /// Grid ticks skipped because the gateway reported no receiver.
    pub idle_ticks: AtomicU64,
}

/// A running ring worker.
pub struct RingOutput {
    id: String,
    counters: Arc<RingCounters>,
    tx: Sender<Arc<SceneCmd>>,
    stop: Arc<AtomicBool>,
    thread: Option<JoinHandle<()>>,
}

impl RingOutput {
    /// Opens the ring and starts the worker. `initial` is shown from the first frame on
    /// (the scene that was live when the output was (re)configured).
    pub fn spawn(
        cfg: RingConfig,
        res: Arc<Resources>,
        sink: EventSink,
        initial: Option<Arc<SceneCmd>>,
    ) -> io::Result<Self> {
        let fps = match cfg.kind {
            RingKind::Preview if cfg.fps.as_f64() > f64::from(PREVIEW_MAX_FPS) => {
                FrameRate::new(PREVIEW_MAX_FPS, 1).expect("valid rate")
            }
            _ => cfg.fps,
        };
        let fourcc = match cfg.kind {
            RingKind::Ndi { alpha: true } => PixelFormat::FOURCC_UYVA,
            RingKind::Ndi { alpha: false } => PixelFormat::FOURCC_UYVY,
            RingKind::Preview => FOURCC_BGRA,
        };
        let layout = Layout {
            width: cfg.width,
            height: cfg.height,
            fourcc,
            fps_num: fps.num(),
            fps_den: fps.den(),
            slot_count: cfg.slots.clamp(pfc_shm::MIN_SLOTS, pfc_shm::MAX_SLOTS),
        };
        let clock = MonotonicUtcClock::default();
        let writer = Writer::open_or_create(&cfg.path, layout, std::process::id(), clock.now())?;

        let (tx, rx) = mpsc::channel();
        let stop = Arc::new(AtomicBool::new(false));
        let counters = Arc::new(RingCounters::default());
        let worker = Worker {
            counters: counters.clone(),
            id: cfg.id.clone(),
            cfg,
            fps,
            res,
            sink: sink.clone(),
            writer,
            rx,
            stop: stop.clone(),
            initial,
        };
        let id = worker.id.clone();
        let thread = std::thread::Builder::new()
            .name(format!("ring-{id}"))
            .spawn(move || {
                let id = worker.id.clone();
                let sink = worker.sink.clone();
                let result =
                    std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| worker.run()));
                if result.is_err() {
                    sink(Event::Status {
                        output_id: id,
                        state: State::Failed,
                        frames_sent: 0,
                        frames_dropped: 0,
                        receivers: 0,
                        message: "output thread panicked".into(),
                    });
                }
            })?;
        Ok(Self {
            id,
            counters,
            tx,
            stop,
            thread: Some(thread),
        })
    }

    pub fn id(&self) -> &str {
        &self.id
    }

    pub fn counters(&self) -> &RingCounters {
        &self.counters
    }

    pub fn set_scene(&self, cmd: Arc<SceneCmd>) {
        let _ = self.tx.send(cmd);
    }

    /// Stops the worker and waits for it. The ring stays on disk with its last frame, so that a
    /// gateway keeps sending it.
    pub fn stop(mut self) {
        self.stop_inner();
    }

    fn stop_inner(&mut self) {
        self.stop.store(true, Ordering::SeqCst);
        if let Some(t) = self.thread.take() {
            let _ = t.join();
        }
    }
}

impl Drop for RingOutput {
    fn drop(&mut self) {
        self.stop_inner();
    }
}

struct Worker {
    counters: Arc<RingCounters>,
    id: String,
    cfg: RingConfig,
    fps: FrameRate,
    res: Arc<Resources>,
    sink: EventSink,
    writer: Writer,
    rx: Receiver<Arc<SceneCmd>>,
    stop: Arc<AtomicBool>,
    initial: Option<Arc<SceneCmd>>,
}

fn preview_kind(kind: RingKind) -> bool {
    matches!(kind, RingKind::Preview)
}

/// Converts a composite into the ring's pixel format; returns the payload.
struct Converter {
    kind: RingKind,
    cache: Vec<u8>,
    scratch: Vec<u8>,
    generation: u64,
    conversions: u64,
}

impl Converter {
    fn new(kind: RingKind, frame_bytes: usize) -> Self {
        Self {
            kind,
            cache: vec![0; frame_bytes],
            scratch: Vec::new(),
            generation: 0,
            conversions: 0,
        }
    }

    /// Reconverts only when the composite changed. Returns the cached payload.
    fn payload(&mut self, f: &FrameRef<'_>) -> &[u8] {
        if f.generation != self.generation {
            self.generation = f.generation;
            self.conversions += 1;
            let (w, h) = (f.width as usize, f.height as usize);
            match self.kind {
                RingKind::Ndi { alpha } => {
                    let format = if alpha {
                        PixelFormat::Uyva
                    } else {
                        PixelFormat::Uyvy
                    };
                    let rgba = f.straight(&mut self.scratch);
                    convert_frame(rgba, w, h, format, &mut self.cache);
                }
                RingKind::Preview => {
                    let rgba = f.straight(&mut self.scratch);
                    for (s, d) in rgba.chunks_exact(4).zip(self.cache.chunks_exact_mut(4)) {
                        d.copy_from_slice(&[s[2], s[1], s[0], s[3]]);
                    }
                }
            }
        }
        &self.cache
    }
}

impl Worker {
    fn status(&self, state: State, sent: u64, dropped: u64, message: &str) {
        (self.sink)(Event::Status {
            output_id: self.id.clone(),
            state,
            frames_sent: sent,
            frames_dropped: dropped,
            receivers: self.writer.receivers(),
            message: message.to_string(),
        });
    }

    fn apply(&self, comp: &mut CpuCompositor, cmd: &SceneCmd, report: bool) {
        let ctx = render_ctx(Instant::now());
        let out = comp.set_scene(&cmd.scene, cmd.transition.as_ref(), &ctx);
        report_warnings(&self.sink, &self.id, out.warnings);
        if report {
            (self.sink)(Event::SceneApplied {
                output_id: self.id.clone(),
                scene_id: cmd.scene_id,
                render_micros: out.render_micros,
            });
        }
    }

    fn run(mut self) {
        let mut comp = CpuCompositor::new(
            self.res.clone(),
            self.cfg.profile,
            self.cfg.width,
            self.cfg.height,
        );
        if let Some(cmd) = self.initial.take() {
            // The first frame already shows the live scene; report so that a pending
            // SceneApplied for this scene id does not wait for this output.
            self.apply(
                &mut comp,
                &SceneCmd {
                    transition: None,
                    ..(*cmd).clone()
                },
                true,
            );
        }
        let layout = *self.writer.layout();
        let mut conv = Converter::new(self.cfg.kind, layout.frame_bytes());
        let mut pacer = Pacer::new(
            MonotonicUtcClock::new(if preview_kind(self.cfg.kind) {
                Duration::ZERO
            } else {
                NDI_SPIN_MARGIN
            }),
            self.fps,
        );
        let ring_full_at_start = self.writer.ring_full_skips();
        let (mut sent, mut grid_skipped) = (0u64, 0u64);
        let mut next_status = Instant::now();
        let mut last_publish = Instant::now();
        let preview = matches!(self.cfg.kind, RingKind::Preview);
        let ndi = matches!(self.cfg.kind, RingKind::Ndi { .. });
        // The composite generation each slot's payload holds (0 = unknown). A slot that already
        // holds the current composite is published again without copying anything.
        let mut slot_gen = vec![0u64; layout.slot_count as usize];
        let mut copies = 0u64;

        self.status(State::Running, 0, 0, "");
        while !self.stop.load(Ordering::SeqCst) {
            // Wait for the next grid deadline, but compose a scene the moment it arrives, so that
            // the newest composite is ready for the very next tick instead of being started at
            // it. Frames are still published only on the grid. The last `SPIN_GUARD` before the
            // deadline belongs to the pacer's precise wait.
            let deadline = pacer.next_deadline();
            loop {
                let now = pacer.clock().now();
                if now >= deadline {
                    break;
                }
                let remaining = ticks_to_duration(deadline - now);
                if remaining <= WAKE_GUARD || self.stop.load(Ordering::SeqCst) {
                    break;
                }
                match self.rx.recv_timeout(remaining - WAKE_GUARD) {
                    Ok(mut cmd) => {
                        while let Ok(newer) = self.rx.try_recv() {
                            cmd = newer;
                        }
                        self.apply(&mut comp, &cmd, true);
                    }
                    Err(mpsc::RecvTimeoutError::Timeout) => break,
                    Err(mpsc::RecvTimeoutError::Disconnected) => {
                        std::thread::sleep(remaining.saturating_sub(WAKE_GUARD));
                        break;
                    }
                }
            }
            let tick = pacer.next_tick();
            grid_skipped += tick.skipped;

            // Only the newest scene matters; older ones were superseded before a frame.
            let mut latest = None;
            while let Ok(c) = self.rx.try_recv() {
                latest = Some(c);
            }
            if let Some(cmd) = latest {
                self.apply(&mut comp, &cmd, true);
            }
            let changed = comp.tick(&render_ctx(Instant::now()));
            let frame = comp.frame();

            // The preview skips unchanged frames, but refreshes the ring once a second so
            // that its heartbeat shows the engine is alive.
            // A source nobody receives is not converted, copied or published (design 03: "no
            // receiver, no work"); the composite above is still maintained. Until the gateway
            // has reported once (heartbeat 0) its receiver count is unknown: keep publishing.
            // When the count turns non-zero the current composite is converted and published in
            // that very tick, i.e. within one frame period.
            let idle = ndi && self.writer.gateway_heartbeat() != 0 && self.writer.receivers() == 0;
            let publish = !idle
                && (!preview
                    || changed
                    || frame.generation != conv.generation
                    || last_publish.elapsed() >= STATUS_INTERVAL);
            if idle {
                self.counters.idle_ticks.fetch_add(1, Ordering::Relaxed);
            }
            if publish {
                match self.writer.acquire() {
                    Some(slot) => {
                        if slot_gen[slot as usize] != frame.generation {
                            let payload = conv.payload(&frame);
                            self.writer.slot_mut(slot).copy_from_slice(payload);
                            self.counters
                                .conversions
                                .store(conv.conversions, Ordering::Relaxed);
                            slot_gen[slot as usize] = frame.generation;
                            copies += 1;
                            self.counters.copies.fetch_add(1, Ordering::Relaxed);
                        }
                        let now = pacer.clock().now();
                        self.writer.publish(slot, tick.deadline, tick.index, now);
                        sent += 1;
                        self.counters.published.fetch_add(1, Ordering::Relaxed);
                        last_publish = Instant::now();
                    }
                    None => { /* counted by the writer as ring_full_skips */ }
                }
            }

            if Instant::now() >= next_status {
                next_status += STATUS_INTERVAL;
                let dropped = grid_skipped + (self.writer.ring_full_skips() - ring_full_at_start);
                self.status(State::Running, sent, dropped, "");
            }
        }
        let dropped = grid_skipped + (self.writer.ring_full_skips() - ring_full_at_start);
        self.counters
            .conversions
            .store(conv.conversions, Ordering::Relaxed);
        eprintln!(
            "pfc-engine: ring {}: {sent} frames published, {copies} payload copies, {} conversions",
            self.id, conv.conversions
        );
        self.status(State::Stopped, sent, dropped, "");
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use pfc_ipc::v1 as pb;
    use pfc_shm::Reader;
    use std::sync::Mutex;

    fn ring_path(name: &str) -> PathBuf {
        let mut p = std::env::temp_dir();
        p.push(format!("pfc-out-test-{name}-{}.ring", std::process::id()));
        let _ = std::fs::remove_file(&p);
        p
    }

    fn collect() -> (EventSink, Arc<Mutex<Vec<Event>>>) {
        let log = Arc::new(Mutex::new(Vec::new()));
        let l2 = log.clone();
        (Arc::new(move |e| l2.lock().unwrap().push(e)), log)
    }

    fn wait_for(mut cond: impl FnMut() -> bool) -> bool {
        let end = Instant::now() + Duration::from_secs(5);
        while Instant::now() < end {
            if cond() {
                return true;
            }
            std::thread::sleep(Duration::from_millis(10));
        }
        false
    }

    fn blue_scene(id: u64) -> Arc<SceneCmd> {
        Arc::new(SceneCmd {
            scene_id: id,
            transition: None,
            scene: pb::Scene {
                background: Some(pb::Background {
                    color: Some(pb::Color {
                        r: 0,
                        g: 0,
                        b: 255,
                        a: None,
                    }),
                    ..Default::default()
                }),
                ..Default::default()
            },
        })
    }

    #[test]
    fn ndi_ring_publishes_every_frame_and_a_new_scene_changes_the_picture() {
        let path = ring_path("ndi");
        let (sink, log) = collect();
        let out = RingOutput::spawn(
            RingConfig {
                id: "ndi1".into(),
                profile: Profile::Audience,
                width: 160,
                height: 90,
                fps: "60".parse().unwrap(),
                path: path.clone(),
                kind: RingKind::Ndi { alpha: false },
                slots: 3,
            },
            Resources::new(false),
            sink,
            None,
        )
        .unwrap();
        let reader = Reader::open(&path).unwrap();
        // Black at first (Y = 16, U = V = 128), re-sent every frame.
        assert!(wait_for(|| reader.try_claim(0).is_some()));
        let first = reader.try_claim(0).unwrap();
        assert_eq!(&reader.frame(first.slot)[..4], &[128, 16, 128, 16]);
        assert!(wait_for(|| reader.try_claim(first.info.seq + 5).is_some()));

        out.set_scene(blue_scene(7));
        assert!(wait_for(|| {
            reader
                .try_claim(0)
                .is_some_and(|c| reader.frame(c.slot)[0] > 200) // blue: U high
        }));
        assert!(wait_for(|| log
            .lock()
            .unwrap()
            .iter()
            .any(|e| matches!(e, Event::SceneApplied { scene_id: 7, .. }))));
        out.stop();
        std::fs::remove_file(&path).unwrap();
    }

    #[test]
    fn a_scene_is_composed_on_arrival_not_at_the_next_tick_and_frames_stay_on_the_grid() {
        // 5 fps: a frame period of 200 ms. Composing at the tick would take up to 200 ms.
        let path = ring_path("latency");
        let (sink, log) = collect();
        let out = RingOutput::spawn(
            RingConfig {
                id: "lat".into(),
                profile: Profile::Audience,
                width: 160,
                height: 90,
                fps: "5".parse().unwrap(),
                path: path.clone(),
                kind: RingKind::Ndi { alpha: false },
                slots: 3,
            },
            Resources::new(false),
            sink,
            None,
        )
        .unwrap();
        let reader = Reader::open(&path).unwrap();
        assert!(wait_for(|| reader.try_claim(0).is_some()));
        let mut times = Vec::new();
        for id in 1..=6u64 {
            std::thread::sleep(Duration::from_millis(37 * id)); // different grid phases
            let sent = Instant::now();
            out.set_scene(blue_scene(id));
            assert!(wait_for(|| log.lock().unwrap().iter().any(
                |e| matches!(e, Event::SceneApplied { scene_id, .. } if *scene_id == id)
            )));
            times.push(sent.elapsed());
        }
        times.sort();
        eprintln!("cue -> composite ready (6 cues, 5 fps ring): {times:?}");
        // The fourth fastest, not the slowest: a busy machine can hold up any one of them. Composing at the
        // tick would take 15, 52, 89, 126, 163 and 178 ms at these phases, so it still fails here.
        assert!(times[3] < Duration::from_millis(60), "{times:?}");
        // Published frames carry grid timecodes: consecutive sequence numbers advance by one
        // frame period (200 ms = 2_000_000 ticks).
        let c = reader.try_claim(0).unwrap();
        assert_eq!(c.info.timecode % 2_000_000, 0, "timecode on the 5 fps grid");
        out.stop();
        std::fs::remove_file(&path).unwrap();
    }

    #[test]
    fn preview_ring_is_bgra_and_limited_to_ten_fps() {
        let path = ring_path("preview");
        let (sink, _log) = collect();
        let out = RingOutput::spawn(
            RingConfig {
                id: "pv".into(),
                profile: Profile::Audience,
                width: 64,
                height: 36,
                fps: "60".parse().unwrap(),
                path: path.clone(),
                kind: RingKind::Preview,
                slots: 3,
            },
            Resources::new(false),
            sink,
            Some(blue_scene(1)),
        )
        .unwrap();
        let reader = Reader::open(&path).unwrap();
        assert_eq!(reader.layout().fourcc, FOURCC_BGRA);
        assert_eq!((reader.layout().fps_num, reader.layout().fps_den), (10, 1));
        assert!(wait_for(|| reader.try_claim(0).is_some()));
        let c = reader.try_claim(0).unwrap();
        // Blue in BGRA order.
        assert_eq!(&reader.frame(c.slot)[..4], &[255, 0, 0, 255]);
        out.stop();
        std::fs::remove_file(&path).unwrap();
    }

    #[test]
    fn conversion_is_cached_per_generation() {
        let (w, h) = (16usize, 8usize);
        let data = vec![10u8; w * h * 4];
        let mk = |generation| FrameRef {
            width: w as u32,
            height: h as u32,
            data: &data,
            opaque: true,
            generation,
        };
        let mut c = Converter::new(RingKind::Ndi { alpha: false }, w * h * 2);
        c.payload(&mk(1));
        c.payload(&mk(1));
        c.payload(&mk(1));
        assert_eq!(c.conversions, 1);
        c.payload(&mk(2));
        assert_eq!(c.conversions, 2);
    }

    /// A stand-in for the NDI gateway: claims every new frame, records what it saw, reports a
    /// settable receiver count and stamps its heartbeat like `ShmRing.Sent` does.
    struct FakeGateway {
        stop: Arc<AtomicBool>,
        receivers: Arc<std::sync::atomic::AtomicU32>,
        seen: Arc<Mutex<Vec<Seen>>>,
        thread: Option<std::thread::JoinHandle<()>>,
    }

    #[derive(Clone, Debug)]
    struct Seen {
        seq: u64,
        timecode: u64,
        grid_index: u64,
        first: [u8; 4],
        last: [u8; 4],
    }

    impl FakeGateway {
        fn start(path: &std::path::Path, receivers: u32) -> Self {
            let stop = Arc::new(AtomicBool::new(false));
            let rc = Arc::new(std::sync::atomic::AtomicU32::new(receivers));
            let seen = Arc::new(Mutex::new(Vec::new()));
            let (st, rc2, sn, p) = (stop.clone(), rc.clone(), seen.clone(), path.to_path_buf());
            let thread = std::thread::spawn(move || {
                let reader = loop {
                    if let Ok(r) = Reader::open(&p) {
                        break r;
                    }
                    std::thread::sleep(Duration::from_millis(2));
                };
                let mut last = 0u64;
                let mut beat = 1u64;
                while !st.load(Ordering::SeqCst) {
                    reader.set_receivers(rc2.load(Ordering::SeqCst));
                    if let Some(c) = reader.try_claim(last) {
                        let f = reader.frame(c.slot);
                        let n = f.len();
                        sn.lock().unwrap().push(Seen {
                            seq: c.info.seq,
                            timecode: c.info.timecode,
                            grid_index: c.info.grid_index,
                            first: f[..4].try_into().unwrap(),
                            last: f[n - 4..].try_into().unwrap(),
                        });
                        last = c.info.seq;
                        beat += 1;
                        reader.sent(c.slot, beat);
                    } else {
                        std::thread::sleep(Duration::from_micros(300));
                    }
                }
            });
            Self {
                stop,
                receivers: rc,
                seen,
                thread: Some(thread),
            }
        }

        fn count(&self) -> usize {
            self.seen.lock().unwrap().len()
        }
    }

    impl Drop for FakeGateway {
        fn drop(&mut self) {
            self.stop.store(true, Ordering::SeqCst);
            if let Some(t) = self.thread.take() {
                let _ = t.join();
            }
        }
    }

    fn spawn_ndi(name: &str, fps: &str, initial: Option<Arc<SceneCmd>>) -> (RingOutput, PathBuf) {
        let path = ring_path(name);
        let (sink, _log) = collect();
        let out = RingOutput::spawn(
            RingConfig {
                id: name.into(),
                profile: Profile::Audience,
                width: 160,
                height: 90,
                fps: fps.parse().unwrap(),
                path: path.clone(),
                kind: RingKind::Ndi { alpha: false },
                slots: 3,
            },
            Resources::new(false),
            sink,
            initial,
        )
        .unwrap();
        (out, path)
    }

    fn red_scene(id: u64) -> Arc<SceneCmd> {
        Arc::new(SceneCmd {
            scene_id: id,
            transition: None,
            scene: pb::Scene {
                background: Some(pb::Background {
                    color: Some(pb::Color {
                        r: 255,
                        g: 0,
                        b: 0,
                        a: None,
                    }),
                    ..Default::default()
                }),
                ..Default::default()
            },
        })
    }

    #[test]
    fn a_still_image_costs_no_copies_once_every_slot_holds_it_and_the_reader_gets_every_frame() {
        let (out, path) = spawn_ndi("still", "60", Some(red_scene(1)));
        let gw = FakeGateway::start(&path, 1);
        assert!(wait_for(|| gw.count() >= 40));
        let copies_after_cycle = out.counters().copies.load(Ordering::Relaxed);
        let published_then = out.counters().published.load(Ordering::Relaxed);
        std::thread::sleep(Duration::from_millis(500));
        let copies_later = out.counters().copies.load(Ordering::Relaxed);
        let published_later = out.counters().published.load(Ordering::Relaxed);
        assert!(
            published_later >= published_then + 20,
            "frames keep coming at the frame rate"
        );
        assert_eq!(
            copies_later, copies_after_cycle,
            "a still costs no copying once the ring has cycled"
        );
        assert!(
            copies_later <= 4,
            "at most one copy per slot, got {copies_later}"
        );
        assert_eq!(out.counters().conversions.load(Ordering::Relaxed), 1);

        // Every published frame reached the reader (seq contiguous) with a grid timecode, and
        // every frame carries the composite (red: U/V = 90/240 at the first pair).
        let rate: pfc_core::FrameRate = "60".parse().unwrap();
        let seen = gw.seen.lock().unwrap().clone();
        for w in seen.windows(2) {
            assert!(w[1].seq > w[0].seq);
            assert!(w[1].grid_index > w[0].grid_index);
        }
        for f in &seen {
            assert_eq!(f.timecode, rate.time_of(f.grid_index));
            assert_eq!(f.first, seen[0].first, "same picture in every slot");
            assert_eq!(f.last, seen[0].last);
        }
        assert_ne!(seen[0].first, [128, 16, 128, 16], "not black");
        drop(gw);
        out.stop();
        std::fs::remove_file(&path).unwrap();
    }

    #[test]
    fn a_changed_scene_reaches_every_reused_slot_and_the_old_picture_never_comes_back() {
        let (out, path) = spawn_ndi("change", "60", Some(red_scene(1)));
        let gw = FakeGateway::start(&path, 1);
        assert!(wait_for(|| gw.count() >= 20));
        out.set_scene(blue_scene(2));
        assert!(wait_for(|| {
            gw.seen
                .lock()
                .unwrap()
                .last()
                .is_some_and(|f| f.first[0] > 200)
        }));
        let at = gw.count();
        assert!(wait_for(|| gw.count() >= at + 20));
        let seen = gw.seen.lock().unwrap().clone();
        let first_blue = seen.iter().position(|f| f.first[0] > 200).unwrap();
        for f in &seen[first_blue..] {
            assert!(
                f.first[0] > 200 && f.last[0] > 200,
                "stale slot content: {f:?}"
            );
        }
        drop(gw);
        out.stop();
        std::fs::remove_file(&path).unwrap();
    }

    #[test]
    fn without_a_receiver_nothing_is_converted_or_published_and_a_new_receiver_gets_the_current_picture_within_a_frame_period(
    ) {
        // 20 fps: a frame period of 50 ms.
        let (out, path) = spawn_ndi("idle", "20", Some(red_scene(1)));
        let gw = FakeGateway::start(&path, 1);
        assert!(wait_for(|| gw.count() >= 10));
        gw.receivers.store(0, Ordering::SeqCst);
        std::thread::sleep(Duration::from_millis(300)); // the gateway reports 0 within a poll
        let c = out.counters();
        let published = c.published.load(Ordering::Relaxed);
        let conversions = c.conversions.load(Ordering::Relaxed);
        let copies = c.copies.load(Ordering::Relaxed);

        // Idle for a while, with a scene change in the middle: the composite is maintained
        // (SceneApplied comes as usual) but nothing is converted or written.
        std::thread::sleep(Duration::from_millis(300));
        out.set_scene(blue_scene(2));
        std::thread::sleep(Duration::from_millis(400));
        assert_eq!(c.published.load(Ordering::Relaxed), published);
        assert_eq!(c.conversions.load(Ordering::Relaxed), conversions);
        assert_eq!(c.copies.load(Ordering::Relaxed), copies);
        assert!(c.idle_ticks.load(Ordering::Relaxed) >= 10);

        // A receiver appears: the blue picture must be published within one frame period.
        let seen_before = gw.count();
        let t0 = Instant::now();
        gw.receivers.store(1, Ordering::SeqCst);
        assert!(wait_for(|| gw
            .seen
            .lock()
            .unwrap()
            .iter()
            .skip(seen_before)
            .any(|f| f.first[0] > 200)));
        let took = t0.elapsed();
        // gateway poll (<= 1 ms here) + one 50 ms frame period + scheduling slack
        assert!(took < Duration::from_millis(150), "took {took:?}");
        // Timecodes stay on the grid across the idle gap.
        let rate: pfc_core::FrameRate = "20".parse().unwrap();
        for f in gw.seen.lock().unwrap().iter() {
            assert_eq!(f.timecode, rate.time_of(f.grid_index));
        }
        drop(gw);
        out.stop();
        std::fs::remove_file(&path).unwrap();
    }

    #[test]
    fn stream_alpha_ring_has_a_transparent_background() {
        let path = ring_path("alpha");
        let (sink, _log) = collect();
        let out = RingOutput::spawn(
            RingConfig {
                id: "st".into(),
                profile: Profile::Stream,
                width: 64,
                height: 36,
                fps: "30".parse().unwrap(),
                path: path.clone(),
                kind: RingKind::Ndi { alpha: true },
                slots: 3,
            },
            Resources::new(false),
            sink,
            Some(blue_scene(1)),
        )
        .unwrap();
        let reader = Reader::open(&path).unwrap();
        assert!(wait_for(|| reader.try_claim(0).is_some()));
        let c = reader.try_claim(0).unwrap();
        let alpha = &reader.frame(c.slot)[64 * 36 * 2..];
        assert!(
            alpha.iter().all(|&a| a == 0),
            "Stream ignores the background colour"
        );
        out.stop();
        std::fs::remove_file(&path).unwrap();
    }
}
