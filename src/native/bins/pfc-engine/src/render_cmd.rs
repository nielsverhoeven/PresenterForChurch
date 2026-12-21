// SPDX-License-Identifier: GPL-3.0-only
//! `pfc-engine render`: one scene to one PNG, for golden frames and manual checks.

use anyhow::{anyhow, Context, Result};
use pfc_render::{Compositor, CpuCompositor, Profile, RenderCtx, Resources};
use std::path::PathBuf;
use std::time::Instant;

pub struct Options {
    pub scene: PathBuf,
    pub profile: Profile,
    pub width: u32,
    pub height: u32,
    pub out: PathBuf,
    pub system_fonts: bool,
    /// Wall clock for the stage clock and timer.
    pub now_ms: i64,
    pub utc_offset_min: i32,
}

pub fn parse_size(s: &str) -> Result<(u32, u32)> {
    let (w, h) = s
        .split_once(['x', 'X'])
        .ok_or_else(|| anyhow!("size must look like 1920x1080"))?;
    let (w, h): (u32, u32) = (w.trim().parse()?, h.trim().parse()?);
    if w < 2 || h < 2 || w > 8192 || h > 8192 {
        return Err(anyhow!("size out of range"));
    }
    Ok((w, h))
}

pub fn run(o: &Options) -> Result<()> {
    let json = std::fs::read_to_string(&o.scene)
        .with_context(|| format!("reading {}", o.scene.display()))?;
    let scene = pfc_render::load_scene_json(&json).map_err(|e| anyhow!("scene file: {e}"))?;
    let res = Resources::new(o.system_fonts);
    let mut c = CpuCompositor::new(res, o.profile, o.width, o.height);
    let ctx = RenderCtx {
        now: Instant::now(),
        wall_unix_ms: o.now_ms,
        utc_offset_min: o.utc_offset_min,
    };
    let outcome = c.set_scene(&scene, None, &ctx);
    for w in &outcome.warnings {
        eprintln!("warning: {}: {}", w.code, w.message);
    }
    let frame = c.frame();
    let mut scratch = Vec::new();
    let straight = frame.straight(&mut scratch);
    let img = image::RgbaImage::from_raw(frame.width, frame.height, straight.to_vec())
        .ok_or_else(|| anyhow!("frame size mismatch"))?;
    img.save(&o.out)
        .with_context(|| format!("writing {}", o.out.display()))?;
    eprintln!(
        "rendered {}x{} {:?} in {} us -> {}",
        o.width,
        o.height,
        o.profile,
        outcome.render_micros,
        o.out.display()
    );
    Ok(())
}
