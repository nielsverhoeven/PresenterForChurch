// SPDX-License-Identifier: GPL-3.0-only
//! Scene compositor of the PfC engine.
//!
//! [`Compositor`] turns a declarative [`pfc_ipc::v1::Scene`] into pixels for one output
//! profile and size. [`CpuCompositor`] is the v0.1 implementation (deviation D-1: `tiny-skia`
//! for pixels, `cosmic-text` for text); a GPU implementation can follow behind the same
//! trait and is checked against the same golden frames.
//!
//! The compositor renders **only when the scene changes, while a fade runs, or when the
//! stage clock ticks over to a new second**; otherwise [`Compositor::tick`] returns `false`
//! and the previous frame stays valid.

mod blend;
mod cpu;
mod fonts;
mod geom;
mod images;
mod prewarm;
mod stage;
mod text;

pub use cpu::{CpuCompositor, Resources};
pub use fonts::BUNDLED_FAMILY;
pub use geom::IRect;
pub use pfc_ipc::v1::Profile;
pub use prewarm::{PrewarmTarget, Prewarmer};
pub use text::TextEngine;

use pfc_ipc::v1 as pb;
use std::time::Instant;

/// Time inputs of a render call. The wall clock is a parameter so that tests and golden
/// frames are deterministic.
#[derive(Clone, Copy, Debug)]
pub struct RenderCtx {
    /// Monotonic time; drives fades.
    pub now: Instant,
    /// Wall clock, milliseconds since the Unix epoch; drives the stage clock and timer.
    pub wall_unix_ms: i64,
    /// Local time zone offset for the stage clock, minutes east of UTC.
    pub utc_offset_min: i32,
}

/// Something went wrong with part of a scene; the rest was rendered.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Warning {
    /// Machine-readable code, e.g. `image_load_failed`.
    pub code: &'static str,
    pub message: String,
}

/// Result of [`Compositor::set_scene`].
#[derive(Clone, Debug, Default)]
pub struct SceneOutcome {
    /// Time spent composing the new scene (not counting the fade).
    pub render_micros: u64,
    pub warnings: Vec<Warning>,
}

/// The frame an output currently shows.
#[derive(Clone, Copy, Debug)]
pub struct FrameRef<'a> {
    pub width: u32,
    pub height: u32,
    /// Premultiplied RGBA, `width * 4` bytes per row.
    pub data: &'a [u8],
    /// Every pixel has alpha 255 (Audience, Stage), so premultiplied equals straight.
    pub opaque: bool,
    /// Increases whenever the pixels changed. Sinks cache conversions per generation.
    pub generation: u64,
}

impl FrameRef<'_> {
    /// Straight (non-premultiplied) RGBA for the colour conversion. Opaque frames are returned
    /// as they are; otherwise the result is written to `scratch`. Fully transparent pixels
    /// become black, as `schema/shm/v1.md` §4 requires.
    pub fn straight<'s>(&'s self, scratch: &'s mut Vec<u8>) -> &'s [u8] {
        if self.opaque {
            return self.data;
        }
        scratch.resize(self.data.len(), 0);
        for (s, d) in self.data.chunks_exact(4).zip(scratch.chunks_exact_mut(4)) {
            let a = u32::from(s[3]);
            match a {
                0 => d.copy_from_slice(&[0, 0, 0, 0]),
                255 => d.copy_from_slice(s),
                _ => {
                    for i in 0..3 {
                        d[i] = ((u32::from(s[i]) * 255 + a / 2) / a).min(255) as u8;
                    }
                    d[3] = s[3];
                }
            }
        }
        scratch
    }
}

/// A compositor for one output (profile and size).
pub trait Compositor: Send {
    fn profile(&self) -> Profile;
    fn size(&self) -> (u32, u32);
    /// Composes `scene` and either shows it at once (CUT) or starts a fade from what is shown.
    fn set_scene(
        &mut self,
        scene: &pb::Scene,
        transition: Option<&pb::Transition>,
        ctx: &RenderCtx,
    ) -> SceneOutcome;
    /// Advances fades and time-dependent content. Returns `true` when the frame changed.
    fn tick(&mut self, ctx: &RenderCtx) -> bool;
    /// `true` while a fade is in progress (the caller should tick at its frame rate).
    fn is_animating(&self) -> bool;
    fn frame(&self) -> FrameRef<'_>;
}

/// Parses a scene file: proto3 JSON of a `Scene`, or of a `SetScene` (a top-level `"scene"` key).
pub fn load_scene_json(json: &str) -> Result<pb::Scene, String> {
    let v: serde_json::Value = serde_json::from_str(json).map_err(|e| e.to_string())?;
    if v.get("scene").is_some() {
        let s: pb::SetScene = serde_json::from_value(v).map_err(|e| e.to_string())?;
        Ok(s.scene.unwrap_or_default())
    } else {
        serde_json::from_value(v).map_err(|e| e.to_string())
    }
}

#[cfg(test)]
mod tests;
