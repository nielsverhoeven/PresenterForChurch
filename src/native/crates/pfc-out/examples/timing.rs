// SPDX-License-Identifier: GPL-3.0-only
//! Timing of the CPU frame path at 1920x1080. Run with
//! `cargo run --release -p pfc-out --example timing`.

use pfc_core::color::{convert_frame, PixelFormat};
use pfc_ipc::v1 as pb;
use pfc_render::{Compositor, CpuCompositor, Profile, RenderCtx, Resources};
use std::time::{Duration, Instant};

fn median(mut v: Vec<Duration>) -> Duration {
    v.sort();
    v[v.len() / 2]
}

fn slide(text: &str) -> pb::Scene {
    pb::Scene {
        background: Some(pb::Background {
            color: Some(pb::Color {
                r: 12,
                g: 28,
                b: 84,
                a: None,
            }),
            ..Default::default()
        }),
        slide: Some(pb::TextSlide {
            text: text.into(),
            footer: "Invented placeholder footer line".into(),
            style: Some(pb::TextStyle {
                size: 0.07,
                bold: true,
                shadow: Some(pb::Shadow {
                    color: None,
                    offset: 0.004,
                    blur: 0.008,
                }),
                outline_width: 0.004,
                ..Default::default()
            }),
            ..Default::default()
        }),
        ..Default::default()
    }
}

fn main() {
    let (w, h) = (1920u32, 1080u32);
    let res = Resources::new(false);
    let mut c = CpuCompositor::new(res.clone(), Profile::Audience, w, h);
    let ctx = |now: Instant| RenderCtx {
        now,
        wall_unix_ms: 0,
        utc_offset_min: 0,
    };

    // Cold: first text ever (font system warm-up, glyph outlines).
    let t = Instant::now();
    c.set_scene(&slide("First line of the slide\nSecond line of the slide\nThird line of the slide\nFourth line of the slide"), None, &ctx(t));
    println!(
        "first text slide, cold caches:        {:>8.2?}",
        t.elapsed()
    );

    // Warm fonts, new text (what a slide change costs when the slide was not pre-rendered).
    let mut times = Vec::new();
    for i in 0..15 {
        let text = format!("Line number {i} of the slide\nAnother line {i} follows here\nAnd a third line {i}\nFourth line {i} ends it");
        let t = Instant::now();
        c.set_scene(&slide(&text), None, &ctx(t));
        times.push(t.elapsed());
    }
    println!(
        "text slide, 4 lines, 1080p, new text: {:>8.2?} (median of 15)",
        median(times)
    );

    // Same slide again: raster cache hit.
    let text = "Cached line one\nCached line two\nCached line three\nCached line four";
    c.set_scene(&slide(text), None, &ctx(Instant::now()));
    let mut times = Vec::new();
    for i in 0..15 {
        // Alternate with a different scene so that the compositor really recomposes.
        let other = slide(&format!("Other {i}"));
        c.set_scene(&other, None, &ctx(Instant::now()));
        let t = Instant::now();
        c.set_scene(&slide(text), None, &ctx(t));
        times.push(t.elapsed());
    }
    println!(
        "same slide again (raster cache hit):  {:>8.2?} (median of 15)",
        median(times)
    );

    // One fade frame.
    let t0 = Instant::now();
    let fade = pb::Transition {
        kind: pb::transition::Kind::Fade as i32,
        duration_ms: 1000,
    };
    c.set_scene(&slide("Fade target\nsecond line"), Some(&fade), &ctx(t0));
    let mut times = Vec::new();
    for i in 1..=15u64 {
        let now = t0 + Duration::from_millis(i * 60);
        let t = Instant::now();
        c.tick(&ctx(now));
        times.push(t.elapsed());
    }
    println!(
        "one fade frame (blend 1080p):         {:>8.2?} (median of 15)",
        median(times)
    );

    // Conversion.
    let frame = c.frame();
    let mut yuv = vec![0u8; PixelFormat::Uyvy.frame_bytes(w as usize, h as usize)];
    let mut times = Vec::new();
    for _ in 0..15 {
        let t = Instant::now();
        convert_frame(
            frame.data,
            w as usize,
            h as usize,
            PixelFormat::Uyvy,
            &mut yuv,
        );
        times.push(t.elapsed());
    }
    println!(
        "RGBA -> UYVY, 1080p:                  {:>8.2?} (median of 15)",
        median(times)
    );
    let mut s = CpuCompositor::new(res, Profile::Stream, w, h);
    s.set_scene(&slide("Stream text"), None, &ctx(Instant::now()));
    let f = s.frame();
    let mut yuva = vec![0u8; PixelFormat::Uyva.frame_bytes(w as usize, h as usize)];
    let mut scratch = Vec::new();
    let mut times = Vec::new();
    for _ in 0..15 {
        let t = Instant::now();
        let straight = f.straight(&mut scratch);
        convert_frame(
            straight,
            w as usize,
            h as usize,
            PixelFormat::Uyva,
            &mut yuva,
        );
        times.push(t.elapsed());
    }
    println!(
        "demultiply + RGBA -> UYVA, 1080p:     {:>8.2?} (median of 15)",
        median(times)
    );

    // The per-frame cost of re-sending a cached still frame: one memcpy.
    let mut slot = vec![0u8; yuv.len()];
    let mut times = Vec::new();
    for _ in 0..30 {
        let t = Instant::now();
        slot.copy_from_slice(&yuv);
        times.push(t.elapsed());
    }
    println!(
        "copy cached UYVY frame into a slot:   {:>8.2?} (median of 30)",
        median(times)
    );
}
