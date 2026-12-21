// SPDX-License-Identifier: GPL-3.0-only
//! The paced publish loop.

use crate::testpattern::TestPattern;
use anyhow::{Context, Result};
use pfc_core::color::{convert_frame, convert_rows, PixelFormat};
use pfc_core::{Clock, FrameRate, Pacer};
use pfc_shm::{Layout, Writer};
use std::fmt;
use std::path::PathBuf;
use std::time::{Duration, Instant};

pub struct Options {
    pub ring: PathBuf,
    pub width: u32,
    pub height: u32,
    pub fps: FrameRate,
    pub format: PixelFormat,
    pub slots: u32,
    pub duration: Option<Duration>,
    pub stats_interval: Duration,
    pub only_with_receivers: bool,
}

#[derive(Debug, Default)]
pub struct Summary {
    pub published: u64,
    pub grid_skipped: u64,
    pub ring_full: u64,
    pub idle_without_receivers: u64,
    pub last_seq: u64,
}

impl fmt::Display for Summary {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(
            f,
            "pfc-engine done: published={} grid_skipped={} ring_full={} idle_without_receivers={} last_seq={}",
            self.published, self.grid_skipped, self.ring_full, self.idle_without_receivers, self.last_seq
        )
    }
}

fn percentile_us(v: &mut [u64], p: f64) -> f64 {
    if v.is_empty() {
        return 0.0;
    }
    v.sort_unstable();
    v[((v.len() as f64 - 1.0) * p).round() as usize] as f64 / 1000.0
}

/// Runs until `opts.duration` has passed (or forever). `log` receives one line per
/// statistics interval.
pub fn run<C: Clock>(opts: &Options, clock: C, log: &mut dyn FnMut(String)) -> Result<Summary> {
    let layout = Layout {
        width: opts.width,
        height: opts.height,
        fourcc: opts.format.fourcc(),
        fps_num: opts.fps.num(),
        fps_den: opts.fps.den(),
        slot_count: opts.slots,
    };
    let mut writer = Writer::open_or_create(&opts.ring, layout, std::process::id(), clock.now())
        .with_context(|| format!("opening ring {}", opts.ring.display()))?;
    let (w, h) = (opts.width as usize, opts.height as usize);
    let mut pattern = TestPattern::new(w, h);
    let mut base_yuv = vec![0u8; opts.format.frame_bytes(w, h)];
    convert_frame(pattern.base(), w, h, opts.format, &mut base_yuv);
    let frames_per_sweep = (opts.fps.as_f64().round() as u64).max(2);

    log(format!(
        "pfc-engine: ring={} {}x{} {} {:?} slots={} (BT.709 limited{})",
        opts.ring.display(),
        w,
        h,
        opts.fps,
        opts.format,
        opts.slots,
        if opts.format.has_alpha() {
            ", straight alpha"
        } else {
            ""
        }
    ));

    let mut pacer = Pacer::new(clock, opts.fps);
    let start = Instant::now();
    let mut next_stats = start + opts.stats_interval;
    let mut work_ns: Vec<u64> = Vec::with_capacity(1024);
    let mut summary = Summary::default();
    let ring_full_at_start = writer.ring_full_skips();

    loop {
        if opts.duration.is_some_and(|d| start.elapsed() >= d) {
            break;
        }
        let tick = pacer.next_tick();
        summary.grid_skipped += tick.skipped;
        let t0 = Instant::now();

        if opts.only_with_receivers && writer.receivers() == 0 && writer.gateway_heartbeat() != 0 {
            summary.idle_without_receivers += 1;
        } else if let Some(slot) = writer.acquire() {
            let dynamic = pattern.dynamic_rows();
            let rgba = pattern.render(tick.index, frames_per_sweep);
            let dst = writer.slot_mut(slot);
            dst.copy_from_slice(&base_yuv);
            for rows in dynamic {
                convert_rows(rgba, w, h, rows, opts.format, dst);
            }
            let now = pacer.clock().now();
            summary.last_seq = writer.publish(slot, tick.deadline, tick.index, now);
            summary.published += 1;
        }
        work_ns.push(t0.elapsed().as_nanos() as u64);

        if Instant::now() >= next_stats {
            next_stats += opts.stats_interval;
            let s = pacer.take_stats();
            let work_p50 = percentile_us(&mut work_ns, 0.50);
            let work_p99 = percentile_us(&mut work_ns, 0.99);
            work_ns.clear();
            log(format!(
                "stats: frames={} grid_skipped={} wake_late_us p50={:.0} p99={:.0} max={:.0} work_us p50={:.0} p99={:.0} ring_full={} receivers={}",
                s.frames,
                s.skipped,
                s.lateness_p50_us,
                s.lateness_p99_us,
                s.lateness_max_us,
                work_p50,
                work_p99,
                writer.ring_full_skips() - ring_full_at_start,
                writer.receivers()
            ));
        }
    }
    summary.ring_full = writer.ring_full_skips() - ring_full_at_start;
    Ok(summary)
}

#[cfg(test)]
mod tests {
    use super::*;
    use pfc_core::MonotonicUtcClock;
    use pfc_shm::Reader;

    fn opts(name: &str, format: PixelFormat, secs_ms: u64) -> Options {
        let mut ring = std::env::temp_dir();
        ring.push(format!(
            "pfc-engine-test-{name}-{}.ring",
            std::process::id()
        ));
        let _ = std::fs::remove_file(&ring);
        Options {
            ring,
            width: 640,
            height: 360,
            fps: "60".parse().unwrap(),
            format,
            slots: 3,
            duration: Some(Duration::from_millis(secs_ms)),
            stats_interval: Duration::from_secs(60),
            only_with_receivers: false,
        }
    }

    #[test]
    fn publishes_paced_frames_with_grid_timecodes() {
        let o = opts("paced", PixelFormat::Uyva, 600);
        let summary = run(&o, MonotonicUtcClock::default(), &mut |_| {}).unwrap();
        // 0.6 s at 60 fps ≈ 36 frames; allow slack for a loaded CI machine.
        assert!((25..=40).contains(&summary.published), "{summary}");
        let r = Reader::open(&o.ring).unwrap();
        let c = r.try_claim(0).unwrap();
        assert_eq!(c.info.seq, summary.last_seq);
        let rate: FrameRate = "60".parse().unwrap();
        assert_eq!(c.info.timecode, rate.time_of(c.info.grid_index));
        let p = TestPattern::new(640, 360);
        assert_eq!(
            p.decode_strip_from_uyvy(r.frame(c.slot)),
            c.info.grid_index as u32
        );
        // Alpha plane present and not trivially opaque.
        let alpha = &r.frame(c.slot)[640 * 360 * 2..];
        assert!(alpha.contains(&0) && alpha.contains(&255));
        std::fs::remove_file(&o.ring).unwrap();
    }

    #[test]
    fn restart_continues_sequence_and_grid() {
        let o = opts("restart", PixelFormat::Uyvy, 200);
        let a = run(&o, MonotonicUtcClock::default(), &mut |_| {}).unwrap();
        let r = Reader::open(&o.ring).unwrap();
        let first = r.try_claim(0).unwrap();
        let b = run(&o, MonotonicUtcClock::default(), &mut |_| {}).unwrap();
        let second = r.try_claim(first.info.seq).unwrap();
        assert_eq!(second.info.seq, a.last_seq + b.published);
        assert!(second.info.grid_index > first.info.grid_index);
        std::fs::remove_file(&o.ring).unwrap();
    }
}
