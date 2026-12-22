// SPDX-License-Identifier: GPL-3.0-only
//! Screen windows: winit for the window, softbuffer to put the CPU composite on the screen.
//!
//! The event loop runs on the **main thread** (a requirement of macOS and of Windows' message
//! loop); everything else talks to it through an [`EventLoopProxy`]. A window composes at its
//! own pixel size (the monitor's native size when fullscreen), so there is never a scaling
//! step; it repaints on scene change, while a fade runs, on the stage clock's second, and
//! on expose/resize.

use crate::{render_ctx, report_warnings, Event, EventSink, SceneCmd, State};
use pfc_core::FrameRate;
use pfc_render::{Compositor, CpuCompositor, Profile, Resources};
use std::collections::HashMap;
use std::num::NonZeroU32;
use std::sync::Arc;
use std::time::{Duration, Instant};
use winit::application::ApplicationHandler;
use winit::dpi::{PhysicalPosition, PhysicalSize};
use winit::event::{ElementState, KeyEvent, WindowEvent};
use winit::event_loop::{
    ActiveEventLoop, ControlFlow, EventLoop, EventLoopProxy, OwnedDisplayHandle,
};
use winit::keyboard::{Key, NamedKey};
use winit::monitor::MonitorHandle;
use winit::window::{Fullscreen, Window, WindowId};

/// One screen output.
#[derive(Clone, Debug, PartialEq)]
pub struct DisplayCfg {
    pub id: String,
    pub profile: Profile,
    pub width: u32,
    pub height: u32,
    pub fps: FrameRate,
    pub monitor_index: i32,
    /// Position and size (physical pixels) of the monitor the operator chose. When given, it
    /// identifies the monitor (together with `monitor_name`) and the index is not used.
    pub monitor_rect: Option<MonitorRect>,
    /// The system's name of the monitor the operator chose; only read together with
    /// `monitor_rect`. Empty or `None` (settings written before the name was stored): the
    /// rectangle alone decides.
    pub monitor_name: Option<String>,
    pub fullscreen: bool,
    pub windowed_debug: bool,
}

/// A monitor's rectangle in the virtual desktop, physical pixels.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct MonitorRect {
    pub x: i32,
    pub y: i32,
    pub width: u32,
    pub height: u32,
}

/// A monitor as reported to the client (`Monitors` message).
#[derive(Clone, Debug, PartialEq)]
pub struct MonitorInfo {
    pub index: i32,
    pub name: String,
    pub rect: MonitorRect,
    pub scale: f64,
    pub primary: bool,
}

/// A monitor that is connected now: what a stored choice is compared with.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Present {
    pub name: String,
    pub rect: MonitorRect,
}

impl Present {
    pub fn new(name: &str, rect: MonitorRect) -> Self {
        Self {
            name: name.to_string(),
            rect,
        }
    }
}

/// The monitor a display output was configured for.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Wanted<'a> {
    pub index: i32,
    pub rect: Option<MonitorRect>,
    pub name: Option<&'a str>,
}

impl DisplayCfg {
    pub fn wanted(&self) -> Wanted<'_> {
        Wanted {
            index: self.monitor_index,
            rect: self.monitor_rect,
            name: self.monitor_name.as_deref(),
        }
    }
}

impl MonitorRect {
    fn contains(&self, x: i64, y: i64) -> bool {
        let (left, top) = (i64::from(self.x), i64::from(self.y));
        x >= left
            && y >= top
            && x < left + i64::from(self.width)
            && y < top + i64::from(self.height)
    }
}

fn present_of(m: &MonitorHandle) -> Present {
    Present {
        name: m.name().unwrap_or_default(),
        rect: rect_of(m),
    }
}

fn rect_of(m: &MonitorHandle) -> MonitorRect {
    let p = m.position();
    let s = m.size();
    MonitorRect {
        x: p.x,
        y: p.y,
        width: s.width,
        height: s.height,
    }
}

/// Which monitor in `monitors` (in engine order) is the primary one: the platform's answer,
/// else (Wayland reports none) the one at the origin of the virtual desktop.
fn primary_index(monitors: &[MonitorHandle], primary: Option<&MonitorHandle>) -> Option<usize> {
    primary
        .and_then(|p| monitors.iter().position(|m| m == p))
        .or_else(|| {
            monitors.iter().position(|m| {
                let r = rect_of(m);
                r.x == 0 && r.y == 0
            })
        })
}

/// Lists the monitors in the engine's order (the order of the operating system).
pub fn describe_monitors(
    monitors: &[MonitorHandle],
    primary: Option<&MonitorHandle>,
) -> Vec<MonitorInfo> {
    let prim = primary_index(monitors, primary);
    monitors
        .iter()
        .enumerate()
        .map(|(i, m)| MonitorInfo {
            index: i as i32,
            name: m.name().unwrap_or_default(),
            rect: rect_of(m),
            scale: m.scale_factor(),
            primary: prim == Some(i),
        })
        .collect()
}

/// Picks the monitor for a display output and never substitutes another one.
///
/// One rule, the same as in the operator application: **a stored position and size is the
/// choice, and a stored name must agree with it**. When the operator chose a monitor, only
/// the monitor at exactly that place, of that size and with that name is that monitor; when
/// it is gone (unplugged, another resolution), the answer is `None` and nothing opens. The
/// name is what tells two monitors apart after one was unplugged: when the projector was the
/// primary display, the operator's own screen moves to the projector's place (the origin) and,
/// with the same resolution, has the projector's rectangle. Settings from before the name
/// was stored carry none; then the rectangle alone decides.
///
/// The index is only used when no rectangle was stored at all (configurations written by
/// hand, the debug window): an index says nothing about which monitor it is once one was
/// unplugged, because the list is renumbered and index 0 is then usually the operator's own
/// screen.
pub fn pick_monitor(monitors: &[Present], wanted: Wanted<'_>) -> Option<usize> {
    match wanted.rect {
        Some(r) => monitors
            .iter()
            .position(|m| m.rect == r && wanted.name.is_none_or(|n| n.is_empty() || n == m.name)),
        None => usize::try_from(wanted.index)
            .ok()
            .filter(|i| *i < monitors.len()),
    }
}

/// The monitor a window is on, from the place of its centre in the virtual desktop. `None`
/// when the centre is on no monitor (a window that is being moved, a platform that reports
/// no position).
pub fn monitor_at(monitors: &[Present], centre: (i64, i64)) -> Option<usize> {
    monitors
        .iter()
        .position(|m| m.rect.contains(centre.0, centre.1))
}

/// Whether an open audience window may stay open: its monitor is still there, and the
/// window is still on it. An operating system moves the windows of an unplugged monitor to
/// a remaining one, which is usually the operator's own screen; such a window is closed.
/// `current` is the monitor the window is on now (`None` when the platform cannot tell,
/// which never closes a window by itself).
pub fn may_stay_open(monitors: &[Present], wanted: Wanted<'_>, current: Option<usize>) -> Stay {
    match pick_monitor(monitors, wanted) {
        None => Stay::MonitorGone,
        Some(i) if current.is_some_and(|c| c != i) => Stay::OnAnotherMonitor,
        Some(_) => Stay::Yes,
    }
}

/// The answer of [`may_stay_open`].
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Stay {
    Yes,
    /// The monitor of the window is not connected: close at once.
    MonitorGone,
    /// The monitor is there but the window is somewhere else. A window system can report this
    /// for a moment while a window is being placed, so it only counts when seen twice in a
    /// row on a window that has been open for a while.
    OnAnotherMonitor,
}

/// Commands for the event loop.
#[derive(Debug)]
pub enum DisplayCommand {
    /// Replaces the set of windows; unchanged windows stay open.
    Configure(Vec<DisplayCfg>),
    SetScene(Arc<SceneCmd>),
    /// Reports the monitors through the event sink.
    ListMonitors,
    Shutdown,
}

pub type DisplayProxy = EventLoopProxy<DisplayCommand>;

/// Creates the event loop. Fails without a display server (headless machines); the caller then
/// reports every display output as failed and carries on with the others.
///
/// A missing system library (for example `libxkbcommon-x11` on a minimal Linux install) makes winit panic instead of
/// returning an error; that is turned into an error as well, so the other outputs keep running.
pub fn create_event_loop() -> Result<EventLoop<DisplayCommand>, String> {
    std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
        EventLoop::<DisplayCommand>::with_user_event()
            .build()
            .map_err(|e| e.to_string())
    }))
    .unwrap_or_else(|panic| {
        let text = panic
            .downcast_ref::<String>()
            .cloned()
            .or_else(|| panic.downcast_ref::<&str>().map(|s| (*s).to_string()))
            .unwrap_or_else(|| "the display system could not be initialised".to_string());
        Err(text)
    })
}

/// Runs the event loop until [`DisplayCommand::Shutdown`]. Call on the main thread.
pub fn run(
    event_loop: EventLoop<DisplayCommand>,
    res: Arc<Resources>,
    sink: EventSink,
) -> Result<(), String> {
    let mut app = App {
        res,
        sink,
        context: None,
        wins: HashMap::new(),
        resumed: false,
        queued: None,
        last: None,
        waiting: Vec::new(),
        next_retry: Instant::now(),
        next_watch: Instant::now(),
        reported: None,
    };
    event_loop.run_app(&mut app).map_err(|e| e.to_string())
}

enum OpenError {
    /// The configured monitor does not exist (yet).
    NoMonitor(String),
    Other(String),
}

struct Win {
    cfg: DisplayCfg,
    /// The operator may close this window (debug window or window on the primary monitor).
    closable: bool,
    window: Arc<Window>,
    surface: softbuffer::Surface<OwnedDisplayHandle, Arc<Window>>,
    comp: CpuCompositor,
    size: (u32, u32),
    presented: u64,
    next_status: Instant,
    opened: Instant,
    /// How many checks in a row found the window on another monitor than its own.
    misplaced: u8,
}

struct App {
    res: Arc<Resources>,
    sink: EventSink,
    context: Option<softbuffer::Context<OwnedDisplayHandle>>,
    wins: HashMap<WindowId, Win>,
    resumed: bool,
    /// A Configure that arrived before the loop was resumed.
    queued: Option<Vec<DisplayCfg>>,
    /// The scene that is live, for windows created later or resized.
    last: Option<Arc<SceneCmd>>,
    /// Outputs whose monitor is not present (yet); retried every two seconds.
    waiting: Vec<DisplayCfg>,
    next_retry: Instant,
    /// When the open windows are next checked against the monitors that are present.
    next_watch: Instant,
    /// The monitor list the client has; a change is reported without being asked.
    reported: Option<Vec<MonitorInfo>>,
}

const RETRY_INTERVAL: Duration = Duration::from_secs(2);
/// How often an open window is checked against the monitor list. A monitor that is
/// unplugged takes its window to another screen; half a second is the longest the audience
/// picture may be visible there.
const WATCH_INTERVAL: Duration = Duration::from_millis(500);
/// A window that was just opened is not yet judged by where it is: the window system may
/// still be placing it.
const SETTLE_TIME: Duration = Duration::from_secs(2);
/// How many checks in a row must find a window on another monitor before it is closed.
const MISPLACED_LIMIT: u8 = 2;

impl App {
    /// The monitors that are connected, with what identifies each. `None` when the window
    /// system could not answer: while a monitor is being unplugged a handle can go stale
    /// between listing it and asking its size, and the windowing library then panics on some
    /// platforms. That must not take the engine (and the NDI outputs) down; the caller tries
    /// again at its next round.
    fn monitor_list(&self, el: &ActiveEventLoop) -> Option<(Vec<MonitorHandle>, Vec<Present>)> {
        std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
            let handles: Vec<MonitorHandle> = el.available_monitors().collect();
            let present = handles.iter().map(present_of).collect();
            (handles, present)
        }))
        .ok()
    }

    /// The list for the client, or `None` when the window system could not answer.
    fn describe(&self, el: &ActiveEventLoop) -> Option<Vec<MonitorInfo>> {
        std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
            let handles: Vec<MonitorHandle> = el.available_monitors().collect();
            describe_monitors(&handles, el.primary_monitor().as_ref())
        }))
        .ok()
    }

    /// Tells the client when a monitor was plugged in, unplugged or changed, so that the
    /// operator can choose again without restarting. Nothing is sent before the client asked
    /// for the list once.
    fn report_monitor_change(&mut self, el: &ActiveEventLoop) {
        if self.reported.is_none() {
            return;
        }
        if let Some(list) = self.describe(el) {
            if self.reported.as_ref() != Some(&list) {
                self.reported = Some(list.clone());
                (self.sink)(Event::Monitors(list));
            }
        }
    }

    fn status(&self, w: &Win, state: State, message: &str) {
        (self.sink)(Event::Status {
            output_id: w.cfg.id.clone(),
            state,
            frames_sent: w.presented,
            frames_dropped: 0,
            receivers: 0,
            message: message.to_string(),
        });
    }

    fn failed(&self, id: &str, message: String) {
        (self.sink)(Event::Status {
            output_id: id.to_string(),
            state: State::Failed,
            frames_sent: 0,
            frames_dropped: 0,
            receivers: 0,
            message,
        });
    }

    fn configure(&mut self, el: &ActiveEventLoop, cfgs: Vec<DisplayCfg>) {
        // Close windows that are gone or changed.
        let stale: Vec<WindowId> = self
            .wins
            .iter()
            .filter(|(_, w)| !cfgs.contains(&w.cfg))
            .map(|(id, _)| *id)
            .collect();
        for id in stale {
            if let Some(w) = self.wins.remove(&id) {
                self.status(&w, State::Stopped, "");
            }
        }
        self.waiting.retain(|w| cfgs.contains(w));
        for cfg in cfgs {
            if self.wins.values().any(|w| w.cfg == cfg) || self.waiting.contains(&cfg) {
                continue;
            }
            self.try_open(el, cfg, true);
        }
    }

    /// Opens a window; when the monitor is not there, reports FAILED (once) and keeps the output
    /// in `waiting` so that it opens by itself when the monitor appears.
    fn try_open(&mut self, el: &ActiveEventLoop, cfg: DisplayCfg, report_failure: bool) {
        match self.open(el, &cfg) {
            Ok(win) => {
                self.status(&win, State::Running, "");
                win.window.request_redraw();
                self.wins.insert(win.window.id(), win);
            }
            Err(OpenError::NoMonitor(message)) => {
                if report_failure {
                    self.failed(&cfg.id, message);
                }
                if !self.waiting.contains(&cfg) {
                    self.waiting.push(cfg);
                }
            }
            Err(OpenError::Other(message)) => {
                // The monitor is there but the window could not be made (the window system is
                // busy re-arranging after a monitor change, for instance): keep trying.
                self.failed(&cfg.id, message);
                if !self.waiting.contains(&cfg) {
                    self.waiting.push(cfg);
                }
            }
        }
    }

    fn retry_waiting(&mut self, el: &ActiveEventLoop) {
        if self.waiting.is_empty() {
            return;
        }
        let Some((_, present)) = self.monitor_list(el) else {
            return;
        };
        for cfg in std::mem::take(&mut self.waiting) {
            if pick_monitor(&present, cfg.wanted()).is_some() {
                self.try_open(el, cfg, true);
            } else {
                self.waiting.push(cfg);
            }
        }
    }

    /// Closes every real audience window whose monitor is gone or that the operating system
    /// moved to another monitor, reports it as failed and keeps the output waiting, so that
    /// it opens again by itself when its monitor is back. The debug window is left alone.
    fn close_displaced(&mut self, el: &ActiveEventLoop) {
        if self.wins.values().all(|w| w.cfg.windowed_debug) {
            return;
        }
        let Some((_, present)) = self.monitor_list(el) else {
            return;
        };
        let now = Instant::now();
        let mut displaced: Vec<WindowId> = Vec::new();
        for (id, w) in &mut self.wins {
            if w.cfg.windowed_debug {
                continue;
            }
            let current = window_centre(&w.window).and_then(|c| monitor_at(&present, c));
            match may_stay_open(&present, w.cfg.wanted(), current) {
                Stay::Yes => w.misplaced = 0,
                Stay::MonitorGone => displaced.push(*id),
                Stay::OnAnotherMonitor => {
                    if now.duration_since(w.opened) < SETTLE_TIME {
                        continue;
                    }
                    w.misplaced = w.misplaced.saturating_add(1);
                    if w.misplaced >= MISPLACED_LIMIT {
                        displaced.push(*id);
                    }
                }
            }
        }
        for id in displaced {
            if let Some(w) = self.wins.remove(&id) {
                self.failed(&w.cfg.id, MONITOR_GONE.to_string());
                if !self.waiting.contains(&w.cfg) {
                    self.waiting.push(w.cfg.clone());
                }
                // Dropping `w` closes the window.
            }
        }
    }

    fn open(&mut self, el: &ActiveEventLoop, cfg: &DisplayCfg) -> Result<Win, OpenError> {
        let (monitors, present) = self
            .monitor_list(el)
            .ok_or_else(|| OpenError::NoMonitor("the monitors could not be listed".to_string()))?;
        let picked = pick_monitor(&present, cfg.wanted());
        // A window for a real audience screen NEVER lands on another monitor. Only the debug
        // window (a normal window for development) opens anywhere when no monitor matches.
        if picked.is_none() && !cfg.windowed_debug {
            return Err(OpenError::NoMonitor(format!(
                "monitor {} not present",
                cfg.monitor_index
            )));
        }
        let monitor: Option<MonitorHandle> = picked.map(|i| monitors[i].clone());
        let on_primary = picked
            .is_some_and(|i| primary_index(&monitors, el.primary_monitor().as_ref()) == Some(i));
        // On the primary monitor the operator's own screen is used: keep the cursor and allow
        // closing the window (Esc, Alt+F4), otherwise it could never be got rid of.
        let closable = cfg.windowed_debug || on_primary;
        let title = format!("PfC output {}", cfg.id);
        let mut attrs = Window::default_attributes().with_title(title);
        let (w, h) = (cfg.width.max(2), cfg.height.max(2));
        if cfg.windowed_debug {
            attrs = attrs
                .with_inner_size(PhysicalSize::new(w, h))
                .with_resizable(true);
        } else if cfg.fullscreen {
            attrs = attrs
                .with_decorations(false)
                .with_fullscreen(Some(Fullscreen::Borderless(monitor)));
        } else {
            attrs = attrs
                .with_decorations(false)
                .with_resizable(false)
                .with_inner_size(PhysicalSize::new(w, h));
            if let Some(m) = &monitor {
                let p = m.position();
                attrs = attrs.with_position(PhysicalPosition::new(p.x, p.y));
            }
        }
        let window = Arc::new(
            el.create_window(attrs)
                .map_err(|e| OpenError::Other(e.to_string()))?,
        );
        if !closable {
            window.set_cursor_visible(false);
        }
        if self.context.is_none() {
            self.context = Some(
                softbuffer::Context::new(el.owned_display_handle())
                    .map_err(|e| OpenError::Other(e.to_string()))?,
            );
        }
        let context = self
            .context
            .as_ref()
            .ok_or_else(|| OpenError::Other("no graphics context".into()))?;
        let surface = softbuffer::Surface::new(context, window.clone())
            .map_err(|e| OpenError::Other(e.to_string()))?;
        let size = window.inner_size();
        let (sw, sh) = (size.width.max(2), size.height.max(2));
        let mut comp = CpuCompositor::new(self.res.clone(), cfg.profile, sw, sh);
        if let Some(cmd) = &self.last {
            let out = comp.set_scene(&cmd.scene, None, &render_ctx(Instant::now()));
            report_warnings(&self.sink, &cfg.id, out.warnings);
        }
        Ok(Win {
            cfg: cfg.clone(),
            closable,
            window,
            surface,
            comp,
            size: (sw, sh),
            presented: 0,
            next_status: Instant::now() + Duration::from_secs(1),
            opened: Instant::now(),
            misplaced: 0,
        })
    }

    fn redraw(&mut self, id: WindowId) {
        let Some(win) = self.wins.get_mut(&id) else {
            return;
        };
        let size = win.window.inner_size();
        if size.width == 0 || size.height == 0 {
            return;
        }
        if (size.width, size.height) != win.size {
            win.size = (size.width, size.height);
            win.comp = CpuCompositor::new(
                self.res.clone(),
                win.cfg.profile,
                size.width.max(2),
                size.height.max(2),
            );
            if let Some(cmd) = &self.last {
                let _ = win
                    .comp
                    .set_scene(&cmd.scene, None, &render_ctx(Instant::now()));
            }
        }
        let (Some(w), Some(h)) = (NonZeroU32::new(size.width), NonZeroU32::new(size.height)) else {
            return;
        };
        if win.surface.resize(w, h).is_err() {
            return;
        }
        let Ok(mut buffer) = win.surface.buffer_mut() else {
            return;
        };
        let frame = win.comp.frame();
        // The frame is premultiplied, which is exactly "over black". The window may be a few
        // pixels off the composite size for one frame while it resizes: copy the overlap.
        let (fw, fh) = (frame.width as usize, frame.height as usize);
        let (bw, bh) = (size.width as usize, size.height as usize);
        if (fw, fh) == (bw, bh) && buffer.len() == fw * fh {
            for (d, s) in buffer.iter_mut().zip(frame.data.chunks_exact(4)) {
                *d = (u32::from(s[0]) << 16) | (u32::from(s[1]) << 8) | u32::from(s[2]);
            }
        } else {
            buffer.fill(0);
            let cols = fw.min(bw);
            for y in 0..fh.min(bh) {
                for x in 0..cols {
                    let s = &frame.data[(y * fw + x) * 4..][..4];
                    if let Some(d) = buffer.get_mut(y * bw + x) {
                        *d = (u32::from(s[0]) << 16) | (u32::from(s[1]) << 8) | u32::from(s[2]);
                    }
                }
            }
        }
        if buffer.present().is_ok() {
            win.presented += 1;
        }
    }
}

impl App {
    /// A projector window on another monitor cannot be closed by accident; the debug window and
    /// a window on the primary monitor can (Esc, Alt+F4). Closing reports the output as stopped
    /// so that the UI shows it as off and can switch it on again.
    fn close_if_allowed(&mut self, id: WindowId) {
        let closable = self.wins.get(&id).is_some_and(|w| w.closable);
        if let Some(w) = closable.then(|| self.wins.remove(&id)).flatten() {
            self.status(&w, State::Stopped, WINDOW_CLOSED);
        }
    }
}

/// The centre of a window in the virtual desktop, or `None` where the platform gives no
/// position (Wayland).
fn window_centre(window: &Window) -> Option<(i64, i64)> {
    let p = window.outer_position().ok()?;
    let s = window.outer_size();
    Some((
        i64::from(p.x) + i64::from(s.width / 2),
        i64::from(p.y) + i64::from(s.height / 2),
    ))
}

/// Message of the `Failed` status of a window that was closed because its monitor went away.
pub const MONITOR_GONE: &str = "monitor not present any more; the window was closed";

/// Message of the `Stopped` status that follows the operator closing a window.
pub const WINDOW_CLOSED: &str = "window closed";

impl ApplicationHandler<DisplayCommand> for App {
    fn resumed(&mut self, el: &ActiveEventLoop) {
        self.resumed = true;
        if let Some(cfgs) = self.queued.take() {
            self.configure(el, cfgs);
        }
    }

    fn user_event(&mut self, el: &ActiveEventLoop, cmd: DisplayCommand) {
        match cmd {
            DisplayCommand::Configure(cfgs) => {
                if self.resumed {
                    self.configure(el, cfgs);
                } else {
                    self.queued = Some(cfgs);
                }
            }
            DisplayCommand::SetScene(cmd) => {
                self.last = Some(cmd.clone());
                for win in self.wins.values_mut() {
                    let out = win.comp.set_scene(
                        &cmd.scene,
                        cmd.transition.as_ref(),
                        &render_ctx(Instant::now()),
                    );
                    report_warnings(&self.sink, &win.cfg.id, out.warnings);
                    (self.sink)(Event::SceneApplied {
                        output_id: win.cfg.id.clone(),
                        scene_id: cmd.scene_id,
                        render_micros: out.render_micros,
                    });
                    win.window.request_redraw();
                }
            }
            DisplayCommand::ListMonitors => {
                let list = self.describe(el).unwrap_or_default();
                self.reported = Some(list.clone());
                (self.sink)(Event::Monitors(list));
            }
            DisplayCommand::Shutdown => {
                let ids: Vec<WindowId> = self.wins.keys().copied().collect();
                for id in ids {
                    if let Some(w) = self.wins.remove(&id) {
                        self.status(&w, State::Stopped, "");
                    }
                }
                el.exit();
            }
        }
    }

    fn window_event(&mut self, _el: &ActiveEventLoop, id: WindowId, event: WindowEvent) {
        match event {
            WindowEvent::RedrawRequested => self.redraw(id),
            WindowEvent::Resized(_) | WindowEvent::ScaleFactorChanged { .. } => {
                if let Some(w) = self.wins.get(&id) {
                    w.window.request_redraw();
                }
            }
            WindowEvent::CloseRequested => self.close_if_allowed(id),
            WindowEvent::KeyboardInput {
                event:
                    KeyEvent {
                        logical_key: Key::Named(NamedKey::Escape),
                        state: ElementState::Pressed,
                        ..
                    },
                ..
            } => self.close_if_allowed(id),
            _ => {}
        }
    }

    fn about_to_wait(&mut self, el: &ActiveEventLoop) {
        let now = Instant::now();
        let ctx = render_ctx(now);
        let mut wake = now + Duration::from_secs(1);
        let mut statuses = Vec::new();
        for win in self.wins.values_mut() {
            if win.comp.tick(&ctx) {
                win.window.request_redraw();
            }
            let next = if win.comp.is_animating() {
                let period = 1.0 / win.cfg.fps.as_f64().clamp(1.0, 120.0);
                now + Duration::from_secs_f64(period)
            } else if win.cfg.profile == Profile::Stage {
                now + Duration::from_millis(200) // stage clock/timer
            } else {
                now + Duration::from_secs(1)
            };
            wake = wake.min(next);
            if now >= win.next_status {
                win.next_status = now + Duration::from_secs(1);
                statuses.push(Event::Status {
                    output_id: win.cfg.id.clone(),
                    state: State::Running,
                    frames_sent: win.presented,
                    frames_dropped: 0,
                    receivers: 0,
                    message: String::new(),
                });
            }
        }
        for e in statuses {
            (self.sink)(e);
        }
        if now >= self.next_watch {
            self.next_watch = now + WATCH_INTERVAL;
            self.close_displaced(el);
            self.report_monitor_change(el);
        }
        if !self.wins.is_empty() {
            wake = wake.min(self.next_watch);
        }
        if !self.waiting.is_empty() && now >= self.next_retry {
            self.next_retry = now + RETRY_INTERVAL;
            self.retry_waiting(el);
        }
        if !self.waiting.is_empty() {
            wake = wake.min(self.next_retry);
        }
        el.set_control_flow(ControlFlow::WaitUntil(wake));
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn r(x: i32, y: i32, w: u32, h: u32) -> MonitorRect {
        MonitorRect {
            x,
            y,
            width: w,
            height: h,
        }
    }

    fn m(name: &str, rect: MonitorRect) -> Present {
        Present::new(name, rect)
    }

    fn by_rect(index: i32, rect: Option<MonitorRect>) -> Wanted<'static> {
        Wanted {
            index,
            rect,
            name: None,
        }
    }

    fn named(index: i32, rect: MonitorRect, name: &'static str) -> Wanted<'static> {
        Wanted {
            index,
            rect: Some(rect),
            name: Some(name),
        }
    }

    #[test]
    fn position_and_size_win_over_the_index() {
        let two = [m("A", r(0, 0, 1920, 1080)), m("B", r(1920, 0, 1920, 1080))];
        // The operator chose the monitor at x=1920 when it had index 1; now it is index 0
        // (the other one was unplugged and the list re-ordered).
        let now = [m("B", r(1920, 0, 1920, 1080))];
        let chosen = Some(r(1920, 0, 1920, 1080));
        assert_eq!(pick_monitor(&two, by_rect(1, chosen)), Some(1));
        assert_eq!(pick_monitor(&now, by_rect(1, chosen)), Some(0));
    }

    #[test]
    fn a_stored_rectangle_that_is_gone_never_falls_back_to_the_index() {
        // Two monitors; the operator chose the second one (index 1) for the audience.
        let chosen = r(1920, 0, 1920, 1080);
        // It is unplugged: only the operator's own screen is left, and it is index 0.
        let left = [m("A", r(0, 0, 1920, 1080))];
        assert_eq!(pick_monitor(&left, by_rect(1, Some(chosen))), None);
        // The dangerous case: the operator's screen was index 1 and the audience monitor index 0
        // (a laptop with the projector as first display). After unplugging, index 0 is the
        // operator's screen. The stored rectangle is gone, so nothing may be picked.
        let chosen_first = r(-1920, 0, 1920, 1080);
        assert_eq!(pick_monitor(&left, by_rect(0, Some(chosen_first))), None);
        // Another resolution on the same place is another monitor as far as the rule goes.
        assert_eq!(
            pick_monitor(&left, by_rect(0, Some(r(0, 0, 1280, 720)))),
            None
        );
    }

    #[test]
    fn the_same_rectangle_under_another_name_is_another_monitor() {
        // The projector is the primary display at the origin, the operator's screen beside it,
        // both 1920x1080.
        let origin = r(0, 0, 1920, 1080);
        let both = [m("PROJECTOR", origin), m("LAPTOP", r(1920, 0, 1920, 1080))];
        assert_eq!(pick_monitor(&both, named(0, origin, "PROJECTOR")), Some(0));
        // The projector is unplugged: the operator's screen becomes the primary display, moves
        // to the origin and has exactly the stored rectangle. It is not the projector.
        let left = [m("LAPTOP", origin)];
        assert_eq!(pick_monitor(&left, named(0, origin, "PROJECTOR")), None);
        assert_eq!(
            may_stay_open(&left, named(0, origin, "PROJECTOR"), Some(0)),
            Stay::MonitorGone
        );
        // The name alone is not enough either: the same projector at another resolution.
        let other_mode = [m("PROJECTOR", r(0, 0, 1280, 720))];
        assert_eq!(
            pick_monitor(&other_mode, named(0, origin, "PROJECTOR")),
            None
        );
        // Settings from before the name was stored: the rectangle alone decides.
        assert_eq!(pick_monitor(&both, by_rect(0, Some(origin))), Some(0));
        let no_name = Wanted {
            index: 0,
            rect: Some(origin),
            name: Some(""),
        };
        assert_eq!(pick_monitor(&both, no_name), Some(0));
    }

    #[test]
    fn the_index_counts_only_without_a_rectangle() {
        let one = [m("A", r(0, 0, 1920, 1080))];
        assert_eq!(pick_monitor(&one, by_rect(0, None)), Some(0));
        // Missing monitor: never the primary one.
        assert_eq!(pick_monitor(&one, by_rect(1, None)), None);
        assert_eq!(pick_monitor(&one, by_rect(-1, None)), None);
        assert_eq!(pick_monitor(&[], by_rect(0, None)), None);
    }

    #[test]
    fn an_open_window_stays_only_on_its_own_monitor() {
        let operator = m("A", r(0, 0, 1920, 1080));
        let audience = m("B", r(1920, 0, 1920, 1080));
        let both = [operator.clone(), audience.clone()];
        let one = [operator];
        let wanted = named(1, audience.rect, "B");
        // On its monitor, or the platform cannot tell: stays.
        assert_eq!(may_stay_open(&both, wanted, Some(1)), Stay::Yes);
        assert_eq!(may_stay_open(&both, wanted, None), Stay::Yes);
        // The monitor was unplugged and the operating system moved the window.
        assert_eq!(may_stay_open(&one, wanted, Some(0)), Stay::MonitorGone);
        assert_eq!(may_stay_open(&one, wanted, None), Stay::MonitorGone);
        // Both monitors present, but the window ended up on the operator's screen.
        assert_eq!(
            may_stay_open(&both, wanted, Some(0)),
            Stay::OnAnotherMonitor
        );
        // Without a stored rectangle the index decides.
        assert_eq!(may_stay_open(&both, by_rect(1, None), Some(1)), Stay::Yes);
        assert_eq!(
            may_stay_open(&one, by_rect(1, None), Some(0)),
            Stay::MonitorGone
        );
    }

    #[test]
    fn a_window_is_on_the_monitor_that_holds_its_centre() {
        let both = [
            m("A", r(0, 0, 1920, 1080)),
            m("B", r(1920, 0, 1920, 1080)),
            m("C", r(-1280, 0, 1280, 720)),
        ];
        assert_eq!(monitor_at(&both, (960, 540)), Some(0));
        assert_eq!(monitor_at(&both, (1920, 0)), Some(1));
        assert_eq!(monitor_at(&both, (-1, 719)), Some(2));
        assert_eq!(monitor_at(&both, (5000, 540)), None);
        assert_eq!(monitor_at(&both, (-640, 900)), None);
    }
}
