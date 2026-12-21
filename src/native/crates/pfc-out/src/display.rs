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
use winit::event::WindowEvent;
use winit::event_loop::{
    ActiveEventLoop, ControlFlow, EventLoop, EventLoopProxy, OwnedDisplayHandle,
};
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
    pub fullscreen: bool,
    pub windowed_debug: bool,
}

/// Commands for the event loop.
#[derive(Debug)]
pub enum DisplayCommand {
    /// Replaces the set of windows; unchanged windows stay open.
    Configure(Vec<DisplayCfg>),
    SetScene(Arc<SceneCmd>),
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
    };
    event_loop.run_app(&mut app).map_err(|e| e.to_string())
}

struct Win {
    cfg: DisplayCfg,
    window: Arc<Window>,
    surface: softbuffer::Surface<OwnedDisplayHandle, Arc<Window>>,
    comp: CpuCompositor,
    size: (u32, u32),
    presented: u64,
    next_status: Instant,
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
}

impl App {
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
        for cfg in cfgs {
            if self.wins.values().any(|w| w.cfg == cfg) {
                continue;
            }
            match self.open(el, &cfg) {
                Ok(win) => {
                    self.status(&win, State::Running, "");
                    win.window.request_redraw();
                    self.wins.insert(win.window.id(), win);
                }
                Err(message) => self.failed(&cfg.id, message),
            }
        }
    }

    fn open(&mut self, el: &ActiveEventLoop, cfg: &DisplayCfg) -> Result<Win, String> {
        let monitor: Option<MonitorHandle> = usize::try_from(cfg.monitor_index)
            .ok()
            .and_then(|i| el.available_monitors().nth(i))
            .or_else(|| el.primary_monitor())
            .or_else(|| el.available_monitors().next());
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
        let window = Arc::new(el.create_window(attrs).map_err(|e| e.to_string())?);
        if !cfg.windowed_debug {
            window.set_cursor_visible(false);
        }
        if self.context.is_none() {
            self.context = Some(
                softbuffer::Context::new(el.owned_display_handle()).map_err(|e| e.to_string())?,
            );
        }
        let context = self.context.as_ref().ok_or("no graphics context")?;
        let surface =
            softbuffer::Surface::new(context, window.clone()).map_err(|e| e.to_string())?;
        let size = window.inner_size();
        let (sw, sh) = (size.width.max(2), size.height.max(2));
        let mut comp = CpuCompositor::new(self.res.clone(), cfg.profile, sw, sh);
        if let Some(cmd) = &self.last {
            let out = comp.set_scene(&cmd.scene, None, &render_ctx(Instant::now()));
            report_warnings(&self.sink, &cfg.id, out.warnings);
        }
        Ok(Win {
            cfg: cfg.clone(),
            window,
            surface,
            comp,
            size: (sw, sh),
            presented: 0,
            next_status: Instant::now() + Duration::from_secs(1),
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
            WindowEvent::CloseRequested => {
                // A projector window cannot be closed by accident; the debug window can.
                let closable = self.wins.get(&id).is_some_and(|w| w.cfg.windowed_debug);
                if let Some(w) = closable.then(|| self.wins.remove(&id)).flatten() {
                    self.status(&w, State::Stopped, "window closed");
                }
            }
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
        el.set_control_flow(ControlFlow::WaitUntil(wake));
    }
}
