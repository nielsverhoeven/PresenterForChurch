// SPDX-License-Identifier: GPL-3.0-only
//! Output sinks of the engine.
//!
//! * [`ring`]: a worker thread per shared-memory ring. NDI rings (UYVY/UYVA) are paced on the
//!   rational frame grid; the preview ring (BGRA) runs at most 10 times per second.
//! * [`display`]: screen windows (winit + softbuffer) on the main thread's event loop.
//!
//! Sinks receive scenes as [`SceneCmd`] and report through an [`EventSink`]; they know nothing
//! about the protocol on stdio.

pub mod display;
pub mod ring;

use pfc_ipc::v1 as pb;
use pfc_render::RenderCtx;
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

/// A scene to show, as received in `SetScene`.
#[derive(Clone, Debug)]
pub struct SceneCmd {
    pub scene_id: u64,
    pub transition: Option<pb::Transition>,
    pub scene: pb::Scene,
}

/// Lifecycle of an output, mirrored in `OutputStatus`.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum State {
    Running,
    Failed,
    Stopped,
}

/// What a sink reports.
#[derive(Clone, Debug)]
pub enum Event {
    Status {
        output_id: String,
        state: State,
        frames_sent: u64,
        frames_dropped: u64,
        receivers: u32,
        message: String,
    },
    SceneApplied {
        output_id: String,
        scene_id: u64,
        render_micros: u64,
    },
    Warning {
        output_id: String,
        code: &'static str,
        message: String,
    },
    /// The monitors of this machine, as the engine sees them.
    Monitors(Vec<display::MonitorInfo>),
}

/// Where sinks send their [`Event`]s.
pub type EventSink = Arc<dyn Fn(Event) + Send + Sync>;

/// Builds the time inputs of a render call from the system clock. The local UTC offset is
/// looked up at most every 30 s (it is only needed for the stage clock).
pub fn render_ctx(now: Instant) -> RenderCtx {
    static OFFSET: Mutex<Option<(Instant, i32)>> = Mutex::new(None);
    let utc_offset_min = {
        let mut guard = OFFSET.lock().unwrap_or_else(|e| e.into_inner());
        match *guard {
            Some((at, off)) if now.saturating_duration_since(at) < Duration::from_secs(30) => off,
            _ => {
                let off = {
                    use chrono::Offset;
                    chrono::Local::now().offset().fix().local_minus_utc() / 60
                };
                *guard = Some((now, off));
                off
            }
        }
    };
    let wall_unix_ms = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map_or(0, |d| d.as_millis() as i64);
    RenderCtx {
        now,
        wall_unix_ms,
        utc_offset_min,
    }
}

/// Forwards compositor warnings as events.
pub(crate) fn report_warnings(
    sink: &EventSink,
    output_id: &str,
    warnings: Vec<pfc_render::Warning>,
) {
    for w in warnings {
        sink(Event::Warning {
            output_id: output_id.to_string(),
            code: w.code,
            message: w.message,
        });
    }
}
