// SPDX-License-Identifier: GPL-3.0-only
//! Golden-frame tests: every `tests/golden-frames/NAME.PROFILE.scene.json` is rendered at
//! 640x360 with the bundled font and compared with `NAME.PROFILE.png`.
//! `PFC_UPDATE_GOLDEN=1` rewrites the references.

use pfc_render::{load_scene_json, Compositor, CpuCompositor, Profile, RenderCtx, Resources};
use std::path::{Path, PathBuf};
use std::time::Instant;

const W: u32 = 640;
const H: u32 = 360;
const WALL_MS: i64 = 1_700_000_000_000;
/// A channel difference above this makes a pixel "different".
const CHANNEL_TOLERANCE: i32 = 8;
/// Fraction of pixels that may be different.
const MAX_DIFFERENT: f64 = 0.0005;

fn dir() -> PathBuf {
    Path::new(env!("CARGO_MANIFEST_DIR")).join("../../../../tests/golden-frames")
}

fn render(path: &Path, profile: Profile) -> image::RgbaImage {
    // Forward slashes also on Windows: a backslash would be an escape inside the JSON string.
    let golden_dir = dir().to_str().unwrap().replace('\\', "/");
    let json = std::fs::read_to_string(path)
        .unwrap()
        .replace("@GOLDEN@", &golden_dir);
    let scene = load_scene_json(&json).unwrap_or_else(|e| panic!("{}: {e}", path.display()));
    let mut c = CpuCompositor::new(Resources::new(false), profile, W, H);
    let ctx = RenderCtx {
        now: Instant::now(),
        wall_unix_ms: WALL_MS,
        utc_offset_min: 0,
    };
    let out = c.set_scene(&scene, None, &ctx);
    assert!(out.warnings.is_empty(), "{:?}", out.warnings);
    let f = c.frame();
    let mut scratch = Vec::new();
    image::RgbaImage::from_raw(W, H, f.straight(&mut scratch).to_vec()).unwrap()
}

fn cases() -> Vec<(String, PathBuf, Profile)> {
    let mut v = Vec::new();
    for e in std::fs::read_dir(dir()).unwrap() {
        let p = e.unwrap().path();
        let name = p.file_name().unwrap().to_string_lossy().to_string();
        let Some(stem) = name.strip_suffix(".scene.json") else {
            continue;
        };
        let (case, profile) = stem.rsplit_once('.').expect("NAME.PROFILE.scene.json");
        let profile = match profile {
            "audience" => Profile::Audience,
            "stream" => Profile::Stream,
            "stage" => Profile::Stage,
            other => panic!("unknown profile {other} in {name}"),
        };
        v.push((
            format!("{case}.{}", stem.rsplit('.').next().unwrap()),
            p,
            profile,
        ));
    }
    v.sort_by(|a, b| a.0.cmp(&b.0));
    v
}

#[test]
fn golden_frames_match() {
    let update = std::env::var_os("PFC_UPDATE_GOLDEN").is_some();
    let cases = cases();
    assert!(cases.len() >= 11, "golden scenes missing: {}", cases.len());
    let mut failures = Vec::new();
    for (name, scene, profile) in cases {
        let got = render(&scene, profile);
        let reference = dir().join(format!("{name}.png"));
        if update {
            got.save(&reference).unwrap();
            continue;
        }
        let want = image::open(&reference)
            .unwrap_or_else(|e| {
                panic!(
                    "{}: {e} (run with PFC_UPDATE_GOLDEN=1)",
                    reference.display()
                )
            })
            .to_rgba8();
        assert_eq!(want.dimensions(), got.dimensions(), "{name}: size");
        let different = got
            .pixels()
            .zip(want.pixels())
            .filter(|(a, b)| {
                // Colour of fully transparent pixels is irrelevant.
                if a.0[3] == 0 && b.0[3] == 0 {
                    return false;
                }
                a.0.iter()
                    .zip(b.0.iter())
                    .any(|(x, y)| (i32::from(*x) - i32::from(*y)).abs() > CHANNEL_TOLERANCE)
            })
            .count();
        let ratio = different as f64 / f64::from(W * H);
        if ratio > MAX_DIFFERENT {
            let actual = std::env::temp_dir().join(format!("pfc-golden-actual-{name}.png"));
            got.save(&actual).unwrap();
            failures.push(format!(
                "{name}: {different} pixels differ ({:.3} %), actual saved to {}",
                ratio * 100.0,
                actual.display()
            ));
        }
    }
    assert!(failures.is_empty(), "{}", failures.join("\n"));
}

#[test]
fn stream_frame_is_transparent_outside_the_text() {
    let img = render(
        &dir().join("stream-alpha.stream.scene.json"),
        Profile::Stream,
    );
    let (w, h) = img.dimensions();
    // No background colour leaks through: the whole top half is empty.
    for y in 0..h / 2 {
        for x in 0..w {
            assert_eq!(img.get_pixel(x, y).0[3], 0, "alpha at {x},{y}");
        }
    }
    let opaque = img.pixels().filter(|p| p.0[3] > 200).count();
    let partial = img.pixels().filter(|p| p.0[3] > 0 && p.0[3] < 255).count();
    assert!(opaque > 300, "text is opaque");
    assert!(partial > 100, "edges and shadow are anti-aliased");
    // Straight alpha: an opaque white fill pixel is white, not darkened by alpha.
    assert!(img
        .pixels()
        .any(|p| p.0[3] == 255 && p.0[0] > 240 && p.0[1] > 240));
}

#[test]
fn audience_frames_are_opaque() {
    for (name, scene, profile) in cases() {
        if profile == Profile::Stream {
            continue;
        }
        let img = render(&scene, profile);
        assert!(
            img.pixels().all(|p| p.0[3] == 255),
            "{name} has transparent pixels"
        );
    }
}

#[test]
fn blank_is_pure_black() {
    let img = render(&dir().join("blank.audience.scene.json"), Profile::Audience);
    assert!(img.pixels().all(|p| p.0 == [0, 0, 0, 255]));
}

#[test]
fn the_same_scene_renders_identically_twice() {
    let p = dir().join("song-footer.audience.scene.json");
    assert_eq!(render(&p, Profile::Audience), render(&p, Profile::Audience));
}
