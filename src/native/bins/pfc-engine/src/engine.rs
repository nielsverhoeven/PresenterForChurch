// SPDX-License-Identifier: GPL-3.0-only
//! `pfc-engine run`: the protocol endpoint.
//!
//! Threads: the **main thread** runs the window event loop (or just waits when no display is
//! available), a **stdin reader** decodes frames, the **controller** owns the output set and
//! writes every reply to stdout, and every ring output has its own **worker** thread
//! (`pfc-out::ring`). The engine keeps no show state beyond "the live scene" and "the output
//! set", both of which the client re-sends after a restart.

use anyhow::Result;
use pfc_core::FrameRate;
use pfc_ipc::v1 as pb;
use pfc_ipc::v1::{from_engine, to_engine};
use pfc_ipc::{read_message, write_message, FrameError, PROTOCOL_VERSION};
use pfc_out::display::{self, DisplayCfg, DisplayCommand, DisplayProxy, MonitorInfo, MonitorRect};
use pfc_out::ring::{RingConfig, RingKind, RingOutput};
use pfc_out::{Event, EventSink, SceneCmd, State};
use pfc_render::{PrewarmTarget, Prewarmer, Profile, Resources};
use std::collections::{BTreeMap, HashMap, HashSet};
use std::io::{Read, Write};
use std::path::Path;
use std::sync::mpsc::{self, Receiver};
use std::sync::Arc;

/// Version reported in `Ready` and by `--version`: `PFC_VERSION` at build time (set by the
/// release pipeline), else the Cargo package version.
pub const VERSION: &str = match option_env!("PFC_VERSION") {
    Some(v) => v,
    None => env!("CARGO_PKG_VERSION"),
};

/// Pending `SceneApplied` replies kept at most.
const MAX_PENDING: usize = 16;

enum Input {
    Message(Box<pb::ToEngine>),
    /// stdin closed: the parent is gone or done.
    Eof,
    /// The stream is out of sync; carries the reason.
    Broken(String),
    Worker(Event),
}

pub fn run_engine<R, W>(input: R, output: W) -> Result<()>
where
    R: Read + Send + 'static,
    W: Write + Send + 'static,
{
    // Ready goes out first: the engine starts with the bundled font only, and the system fonts
    // (seconds on a PC with thousands of fonts) are scanned on a background thread. A slide
    // that uses a system font before the scan finished is drawn in the bundled font once and
    // redrawn on the next scene.
    let res = Resources::new_deferred();
    {
        let res = res.clone();
        let _ = std::thread::Builder::new()
            .name("warm-up".into())
            .spawn(move || {
                let t = std::time::Instant::now();
                res.warm_up();
                eprintln!("pfc-engine: warm-up took {:?}", t.elapsed());
                let t = std::time::Instant::now();
                let n = res.load_system_fonts();
                eprintln!("pfc-engine: {n} system font faces in {:?}", t.elapsed());
            });
    }
    let (tx, rx) = mpsc::channel::<Input>();

    let sink: EventSink = {
        let tx = std::sync::Mutex::new(tx.clone());
        Arc::new(move |e| {
            let _ = tx
                .lock()
                .unwrap_or_else(|p| p.into_inner())
                .send(Input::Worker(e));
        })
    };

    // The event loop must be created on this (the main) thread.
    let (event_loop, display_error) = match display::create_event_loop() {
        Ok(el) => (Some(el), String::new()),
        Err(e) => (None, e),
    };
    let proxy = event_loop.as_ref().map(|el| el.create_proxy());
    if event_loop.is_none() {
        eprintln!("pfc-engine: no display available ({display_error}); screen outputs will fail");
    }

    std::thread::Builder::new()
        .name("stdin".into())
        .spawn(move || {
            let mut input = std::io::BufReader::new(input);
            loop {
                match read_message::<pb::ToEngine, _>(&mut input) {
                    Ok(m) => {
                        if tx.send(Input::Message(Box::new(m))).is_err() {
                            break;
                        }
                    }
                    Err(FrameError::Eof) => {
                        let _ = tx.send(Input::Eof);
                        break;
                    }
                    Err(e) => {
                        let _ = tx.send(Input::Broken(e.to_string()));
                        break;
                    }
                }
            }
        })?;

    let controller = Controller {
        out: output,
        res: res.clone(),
        proxy,
        display_error,
        rings: HashMap::new(),
        outputs: Vec::new(),
        display_ids: HashSet::new(),
        active: HashSet::new(),
        last_scene: None,
        pending: BTreeMap::new(),
        warned: HashSet::new(),
        fonts_loaded: HashSet::new(),
        sink: sink.clone(),
        prewarmer: Prewarmer::new(&res).ok(),
    };
    let controller_thread = std::thread::Builder::new()
        .name("controller".into())
        .spawn(move || controller.run(rx))?;

    match event_loop {
        Some(el) => {
            if let Err(e) = display::run(el, res, sink) {
                eprintln!("pfc-engine: window event loop ended with an error: {e}");
            }
        }
        None => { /* headless: nothing to drive on this thread */ }
    }
    match controller_thread.join() {
        Ok(r) => r,
        Err(_) => Err(anyhow::anyhow!("controller thread panicked")),
    }
}

struct Pending {
    waiting: HashSet<String>,
    max_micros: u64,
}

struct Controller<W: Write> {
    out: W,
    res: Arc<Resources>,
    proxy: Option<DisplayProxy>,
    display_error: String,
    rings: HashMap<String, (pb::Output, RingOutput)>,
    /// The current output set (valid and invalid ones), to diff the next Configure against.
    outputs: Vec<pb::Output>,
    display_ids: HashSet<String>,
    /// Outputs that currently show pictures; a scene is "applied" when all of them did.
    active: HashSet<String>,
    last_scene: Option<Arc<SceneCmd>>,
    pending: BTreeMap<u64, Pending>,
    warned: HashSet<String>,
    fonts_loaded: HashSet<String>,
    sink: EventSink,
    /// `None` when the thread could not be started: Prewarm is then ignored.
    prewarmer: Option<Prewarmer>,
}

impl<W: Write> Controller<W> {
    fn send(&mut self, msg: from_engine::Msg) -> bool {
        let frame = pb::FromEngine { msg: Some(msg) };
        write_message(&mut self.out, &frame).is_ok()
    }

    fn error(&mut self, code: &str, message: impl Into<String>) -> bool {
        self.send(from_engine::Msg::Error(pb::Error {
            code: code.to_string(),
            message: message.into(),
        }))
    }

    fn status(&mut self, id: &str, state: pb::OutputState, message: &str) -> bool {
        self.send(from_engine::Msg::OutputStatus(pb::OutputStatus {
            output_id: id.to_string(),
            state: state as i32,
            message: message.to_string(),
            ..Default::default()
        }))
    }

    fn run(mut self, rx: Receiver<Input>) -> Result<()> {
        let ready = from_engine::Msg::Ready(pb::Ready {
            engine_version: VERSION.to_string(),
            protocol_version: PROTOCOL_VERSION,
        });
        if !self.send(ready) {
            return Ok(());
        }
        self.request_monitors();
        while let Ok(input) = rx.recv() {
            let keep_going = match input {
                Input::Message(m) => self.handle(*m),
                Input::Worker(e) => self.worker_event(e),
                Input::Eof => false,
                Input::Broken(why) => {
                    self.error("protocol", format!("input stream broken: {why}"));
                    false
                }
            };
            if !keep_going {
                break;
            }
        }
        self.shutdown();
        Ok(())
    }

    /// Asks the window loop for the monitor list; without a display the list is empty.
    fn request_monitors(&mut self) -> bool {
        match &self.proxy {
            Some(p) if p.send_event(DisplayCommand::ListMonitors).is_ok() => true,
            _ => self.send_monitors(&[]),
        }
    }

    fn send_monitors(&mut self, list: &[MonitorInfo]) -> bool {
        let monitors = list
            .iter()
            .map(|m| pb::MonitorInfo {
                index: m.index,
                name: m.name.clone(),
                x: m.rect.x,
                y: m.rect.y,
                width: m.rect.width,
                height: m.rect.height,
                scale: m.scale,
                primary: m.primary,
            })
            .collect();
        self.send(from_engine::Msg::Monitors(pb::Monitors { monitors }))
    }

    fn shutdown(&mut self) {
        for (_, (_, ring)) in self.rings.drain() {
            ring.stop();
        }
        if let Some(p) = &self.proxy {
            let _ = p.send_event(DisplayCommand::Shutdown);
        }
    }

    fn handle(&mut self, m: pb::ToEngine) -> bool {
        match m.msg {
            Some(to_engine::Msg::Configure(c)) => self.configure(c),
            Some(to_engine::Msg::SetScene(s)) => self.set_scene(s),
            Some(to_engine::Msg::Ping(p)) => {
                self.send(from_engine::Msg::Pong(pb::Pong { nonce: p.nonce }))
            }
            Some(to_engine::Msg::Prewarm(p)) => {
                self.prewarm(p);
                true
            }
            Some(to_engine::Msg::ListMonitors(_)) => {
                self.request_monitors();
                true
            }
            Some(to_engine::Msg::Shutdown(_)) => false,
            None => self.error("protocol", "empty message"),
        }
    }

    fn configure(&mut self, c: pb::Configure) -> bool {
        let mut ok = true;
        for dir in &c.font_dirs {
            if self.fonts_loaded.contains(dir) {
                continue;
            }
            if Path::new(dir).is_dir() {
                let n = self.res.add_font_dir(Path::new(dir));
                eprintln!("pfc-engine: loaded {n} font faces from {dir}");
                self.fonts_loaded.insert(dir.clone());
            } else {
                ok &= self.error("font_dir", format!("not a folder: {dir}"));
            }
        }

        // Stop what is gone or changed.
        let wanted: HashMap<&str, &pb::Output> =
            c.outputs.iter().map(|o| (o.id.as_str(), o)).collect();
        let stale: Vec<String> = self
            .rings
            .iter()
            .filter(|(id, (cfg, _))| wanted.get(id.as_str()).is_none_or(|o| *o != cfg))
            .map(|(id, _)| id.clone())
            .collect();
        for id in stale {
            if let Some((_, ring)) = self.rings.remove(&id) {
                ring.stop();
            }
            self.active.remove(&id);
        }
        self.active.retain(|id| wanted.contains_key(id.as_str()));
        for id in std::mem::take(&mut self.display_ids) {
            if wanted.contains_key(id.as_str()) {
                self.display_ids.insert(id);
            }
        }

        let mut displays = Vec::new();
        let mut seen = HashSet::new();
        for o in &c.outputs {
            if o.id.is_empty() || !seen.insert(o.id.clone()) {
                ok &= self.error(
                    "bad_configure",
                    format!("output id missing or duplicate: '{}'", o.id),
                );
                continue;
            }
            match self.build_output(o) {
                Ok(Built::Ring(cfg)) => {
                    if self.rings.contains_key(&o.id) {
                        continue; // unchanged, keeps running
                    }
                    ok &= self.status(&o.id, pb::OutputState::Starting, "");
                    match RingOutput::spawn(
                        cfg,
                        self.res.clone(),
                        self.sink.clone(),
                        self.last_scene.clone(),
                    ) {
                        Ok(ring) => {
                            self.active.insert(o.id.clone());
                            self.rings.insert(o.id.clone(), (o.clone(), ring));
                        }
                        Err(e) => {
                            ok &= self.status(
                                &o.id,
                                pb::OutputState::Failed,
                                &format!("cannot open ring: {e}"),
                            );
                        }
                    }
                }
                Ok(Built::Display(cfg)) => {
                    if self.proxy.is_some() {
                        self.display_ids.insert(o.id.clone());
                        self.active.insert(o.id.clone());
                        displays.push(cfg);
                    } else {
                        let msg = format!("no display available: {}", self.display_error);
                        ok &= self.status(&o.id, pb::OutputState::Failed, &msg);
                    }
                }
                Err(msg) => {
                    ok &= self.status(&o.id, pb::OutputState::Failed, &msg);
                }
            }
        }
        if let Some(p) = &self.proxy {
            if p.send_event(DisplayCommand::Configure(displays)).is_err() {
                eprintln!("pfc-engine: window event loop is gone");
            }
        }
        self.outputs = c.outputs;
        // Waiting scenes must not wait for outputs that no longer exist.
        let active = self.active.clone();
        for p in self.pending.values_mut() {
            p.waiting.retain(|id| active.contains(id));
        }
        self.flush_pending();
        ok
    }

    fn build_output(&self, o: &pb::Output) -> Result<Built, String> {
        let profile = Profile::try_from(o.profile).map_err(|_| "unknown profile".to_string())?;
        if o.width < 2 || o.height < 2 {
            return Err("width and height must be at least 2".into());
        }
        let fps = o.fps.unwrap_or_default();
        let fps = FrameRate::new(fps.num, fps.den.max(1)).ok_or("invalid frame rate")?;
        match &o.target {
            Some(pb::output::Target::Display(d)) => Ok(Built::Display(DisplayCfg {
                id: o.id.clone(),
                profile,
                width: o.width,
                height: o.height,
                fps,
                monitor_index: d.monitor_index,
                monitor_rect: d.monitor_rect.as_ref().map(|r| MonitorRect {
                    x: r.x,
                    y: r.y,
                    width: r.width,
                    height: r.height,
                }),
                monitor_name: Some(d.monitor_name.clone()).filter(|n| !n.is_empty()),
                monitor_layout: d
                    .monitor_layout
                    .iter()
                    .map(|r| MonitorRect {
                        x: r.x,
                        y: r.y,
                        width: r.width,
                        height: r.height,
                    })
                    .collect(),
                fullscreen: d.fullscreen,
                windowed_debug: d.windowed_debug,
            })),
            Some(pb::output::Target::NdiRing(r)) => {
                if r.path.is_empty() {
                    return Err("ring path is empty".into());
                }
                if o.width % 2 != 0 {
                    return Err("NDI ring width must be even".into());
                }
                Ok(Built::Ring(RingConfig {
                    id: o.id.clone(),
                    profile,
                    width: o.width,
                    height: o.height,
                    fps,
                    path: r.path.clone().into(),
                    kind: RingKind::Ndi { alpha: r.alpha },
                    slots: 3,
                }))
            }
            Some(pb::output::Target::PreviewRing(r)) => {
                if r.path.is_empty() {
                    return Err("ring path is empty".into());
                }
                Ok(Built::Ring(RingConfig {
                    id: o.id.clone(),
                    profile,
                    width: o.width,
                    height: o.height,
                    fps,
                    path: r.path.clone().into(),
                    kind: RingKind::Preview,
                    slots: 3,
                }))
            }
            None => Err("output has no target".into()),
        }
    }

    /// Hands the hint to the background thread; never blocks.
    fn prewarm(&mut self, p: pb::Prewarm) {
        let Some(pre) = &self.prewarmer else { return };
        let mut targets: Vec<PrewarmTarget> = Vec::new();
        for o in &self.outputs {
            let Ok(profile) = Profile::try_from(o.profile) else {
                continue;
            };
            if o.width < 2 || o.height < 2 || o.target.is_none() {
                continue;
            }
            let t = PrewarmTarget {
                profile,
                width: o.width,
                height: o.height,
            };
            if !targets.contains(&t) {
                targets.push(t);
            }
        }
        pre.submit(p.scenes, targets);
    }

    fn set_scene(&mut self, s: pb::SetScene) -> bool {
        let cmd = Arc::new(SceneCmd {
            scene_id: s.scene_id,
            transition: s.transition,
            scene: s.scene.unwrap_or_default(),
        });
        self.last_scene = Some(cmd.clone());
        self.warned.clear();
        for (_, ring) in self.rings.values() {
            ring.set_scene(cmd.clone());
        }
        if let Some(p) = &self.proxy {
            let _ = p.send_event(DisplayCommand::SetScene(cmd.clone()));
        }
        self.pending.insert(
            s.scene_id,
            Pending {
                waiting: self.active.clone(),
                max_micros: 0,
            },
        );
        while self.pending.len() > MAX_PENDING {
            self.pending.pop_first();
        }
        self.flush_pending()
    }

    /// Sends `SceneApplied` for every scene all active outputs have composed.
    fn flush_pending(&mut self) -> bool {
        let done: Vec<u64> = self
            .pending
            .iter()
            .filter(|(_, p)| p.waiting.is_empty())
            .map(|(id, _)| *id)
            .collect();
        let mut ok = true;
        for id in done {
            if let Some(p) = self.pending.remove(&id) {
                ok &= self.send(from_engine::Msg::SceneApplied(pb::SceneApplied {
                    scene_id: id,
                    render_micros: p.max_micros,
                }));
            }
        }
        ok
    }

    fn worker_event(&mut self, e: Event) -> bool {
        match e {
            Event::Status {
                output_id,
                state,
                frames_sent,
                frames_dropped,
                receivers,
                message,
            } => {
                let closed = state == State::Stopped && !message.is_empty();
                if state == State::Failed || closed {
                    self.active.remove(&output_id);
                    for p in self.pending.values_mut() {
                        p.waiting.remove(&output_id);
                    }
                }
                let state = match state {
                    State::Running => pb::OutputState::Running,
                    State::Failed => pb::OutputState::Failed,
                    State::Stopped => pb::OutputState::Stopped,
                };
                let ok = self.send(from_engine::Msg::OutputStatus(pb::OutputStatus {
                    output_id,
                    state: state as i32,
                    frames_sent,
                    frames_dropped,
                    receivers,
                    message,
                }));
                ok & self.flush_pending()
            }
            Event::SceneApplied {
                output_id,
                scene_id,
                render_micros,
            } => {
                if let Some(p) = self.pending.get_mut(&scene_id) {
                    p.waiting.remove(&output_id);
                    p.max_micros = p.max_micros.max(render_micros);
                }
                self.flush_pending()
            }
            Event::Monitors(list) => self.send_monitors(&list),
            Event::Warning {
                output_id,
                code,
                message,
            } => {
                if self.warned.insert(format!("{code}:{message}")) {
                    self.error(code, format!("{output_id}: {message}"))
                } else {
                    true
                }
            }
        }
    }
}

enum Built {
    Ring(RingConfig),
    Display(DisplayCfg),
}
