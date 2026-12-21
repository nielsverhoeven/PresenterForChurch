// SPDX-License-Identifier: GPL-3.0-only
//! Behavioural tests of the compositor. Pixel-exact references are in `tests/golden.rs`.

use super::*;
use pfc_ipc::v1 as pb;
use std::time::Duration;

fn ctx(now: Instant) -> RenderCtx {
    RenderCtx {
        now,
        wall_unix_ms: 1_000_000,
        utc_offset_min: 0,
    }
}

fn comp(profile: Profile) -> CpuCompositor {
    CpuCompositor::new(Resources::new(false), profile, 320, 180)
}

fn white() -> Option<pb::Color> {
    Some(pb::Color {
        r: 255,
        g: 255,
        b: 255,
        a: None,
    })
}

fn text_scene() -> pb::Scene {
    pb::Scene {
        background: Some(pb::Background {
            color: Some(pb::Color {
                r: 0,
                g: 0,
                b: 120,
                a: None,
            }),
            ..Default::default()
        }),
        slide: Some(pb::TextSlide {
            text: "First line of the slide\nSecond line".into(),
            style: Some(pb::TextStyle {
                size: 0.1,
                color: white(),
                ..Default::default()
            }),
            ..Default::default()
        }),
        stage: Some(pb::StageContent {
            current_text: "Current".into(),
            next_text: "Next".into(),
            ..Default::default()
        }),
        ..Default::default()
    }
}

fn px(f: &FrameRef, x: u32, y: u32) -> [u8; 4] {
    let i = ((y * f.width + x) * 4) as usize;
    f.data[i..i + 4].try_into().unwrap()
}

#[test]
fn initial_frames_are_black_or_transparent() {
    let a = comp(Profile::Audience);
    assert_eq!(px(&a.frame(), 5, 5), [0, 0, 0, 255]);
    let s = comp(Profile::Stream);
    assert_eq!(px(&s.frame(), 5, 5), [0, 0, 0, 0]);
    assert!(a.frame().opaque && !s.frame().opaque);
}

#[test]
fn audience_shows_background_and_text_stream_is_transparent_around_text() {
    let now = Instant::now();
    let mut a = comp(Profile::Audience);
    a.set_scene(&text_scene(), None, &ctx(now));
    assert_eq!(px(&a.frame(), 2, 2), [0, 0, 120, 255]);
    assert!(a.frame().data.chunks(4).any(|p| p[0] > 200), "text pixels");

    let mut s = comp(Profile::Stream);
    s.set_scene(&text_scene(), None, &ctx(now));
    let f = s.frame();
    assert_eq!(px(&f, 2, 2), [0, 0, 0, 0], "no background on Stream");
    let transparent = f.data.chunks(4).filter(|p| p[3] == 0).count();
    let opaque = f.data.chunks(4).filter(|p| p[3] > 200).count();
    assert!(transparent > f.data.len() / 4 / 2, "mostly transparent");
    assert!(opaque > 50, "text is opaque somewhere");
}

#[test]
fn blank_is_black_on_audience_transparent_on_stream_and_ignored_on_stage() {
    let now = Instant::now();
    let mut scene = text_scene();
    scene.blank = true;
    let mut a = comp(Profile::Audience);
    a.set_scene(&scene, None, &ctx(now));
    assert!(a.frame().data.chunks(4).all(|p| p == [0, 0, 0, 255]));
    let mut s = comp(Profile::Stream);
    s.set_scene(&scene, None, &ctx(now));
    assert!(s.frame().data.iter().all(|&b| b == 0));
    let mut st = comp(Profile::Stage);
    st.set_scene(&scene, None, &ctx(now));
    assert!(
        st.frame().data.chunks(4).any(|p| p[0] > 200),
        "stage text still visible while blanked"
    );
}

#[test]
fn stage_profile_ignores_slide_layers() {
    let now = Instant::now();
    let mut scene = text_scene();
    scene.stage = None;
    let mut st = comp(Profile::Stage);
    st.set_scene(&scene, None, &ctx(now));
    assert!(st.frame().data.chunks(4).all(|p| p == [0, 0, 0, 255]));
}

#[test]
fn identical_scene_does_not_bump_generation() {
    let now = Instant::now();
    let mut a = comp(Profile::Audience);
    a.set_scene(&text_scene(), None, &ctx(now));
    let g = a.frame().generation;
    a.set_scene(&text_scene(), None, &ctx(now));
    assert_eq!(a.frame().generation, g);
    assert!(!a.tick(&ctx(now)), "nothing to do when nothing changes");
}

#[test]
fn text_is_rasterised_once_for_repeated_scenes() {
    let res = Resources::new(false);
    let now = Instant::now();
    let mut a = CpuCompositor::new(res.clone(), Profile::Audience, 320, 180);
    let mut b = CpuCompositor::new(res.clone(), Profile::Stream, 320, 180);
    a.set_scene(&text_scene(), None, &ctx(now));
    let misses = res.text_misses();
    b.set_scene(&text_scene(), None, &ctx(now));
    assert_eq!(
        res.text_misses(),
        misses,
        "shared raster cache across outputs"
    );
}

#[test]
fn fade_blends_between_old_and_new_and_ends_on_the_new_frame() {
    let t0 = Instant::now();
    let mut a = comp(Profile::Audience);
    let red = pb::Scene {
        background: Some(pb::Background {
            color: Some(pb::Color {
                r: 200,
                g: 0,
                b: 0,
                a: None,
            }),
            ..Default::default()
        }),
        ..Default::default()
    };
    let fade = pb::Transition {
        kind: pb::transition::Kind::Fade as i32,
        duration_ms: 400,
    };
    let out = a.set_scene(&red, Some(&fade), &ctx(t0));
    assert!(out.warnings.is_empty());
    assert!(a.is_animating());
    assert_eq!(
        px(&a.frame(), 1, 1),
        [0, 0, 0, 255],
        "fade starts from the old frame"
    );

    assert!(a.tick(&ctx(t0 + Duration::from_millis(200))));
    let mid = px(&a.frame(), 1, 1);
    assert!((95..=105).contains(&mid[0]), "half way: {mid:?}");
    assert_eq!(mid[3], 255);

    assert!(a.tick(&ctx(t0 + Duration::from_millis(250))));
    assert!(px(&a.frame(), 1, 1)[0] > mid[0], "monotonic");

    assert!(a.tick(&ctx(t0 + Duration::from_millis(400))));
    assert_eq!(px(&a.frame(), 1, 1), [200, 0, 0, 255]);
    assert!(!a.is_animating());
    assert!(
        !a.tick(&ctx(t0 + Duration::from_millis(450))),
        "idle after the fade"
    );
}

#[test]
fn fade_from_a_running_fade_starts_at_the_blended_frame() {
    let t0 = Instant::now();
    let mut a = comp(Profile::Audience);
    let bg = |r| pb::Scene {
        background: Some(pb::Background {
            color: Some(pb::Color {
                r,
                g: 0,
                b: 0,
                a: None,
            }),
            ..Default::default()
        }),
        ..Default::default()
    };
    let fade = pb::Transition {
        kind: pb::transition::Kind::Fade as i32,
        duration_ms: 1000,
    };
    a.set_scene(&bg(200), Some(&fade), &ctx(t0));
    a.tick(&ctx(t0 + Duration::from_millis(500)));
    let mid = px(&a.frame(), 0, 0)[0];
    a.set_scene(&bg(0), Some(&fade), &ctx(t0 + Duration::from_millis(500)));
    assert_eq!(px(&a.frame(), 0, 0)[0], mid, "no jump when interrupted");
}

#[test]
fn stream_fade_keeps_alpha_consistent() {
    let t0 = Instant::now();
    let mut s = comp(Profile::Stream);
    let fade = pb::Transition {
        kind: pb::transition::Kind::Fade as i32,
        duration_ms: 400,
    };
    s.set_scene(&text_scene(), Some(&fade), &ctx(t0));
    s.tick(&ctx(t0 + Duration::from_millis(200)));
    let f = s.frame();
    // Premultiplied data: no channel may exceed alpha.
    assert!(f
        .data
        .chunks(4)
        .all(|p| p[0] <= p[3] && p[1] <= p[3] && p[2] <= p[3]));
    let mut scratch = Vec::new();
    let straight = f.straight(&mut scratch);
    assert_eq!(straight.len(), f.data.len());
}

#[test]
fn straight_conversion_demultiplies() {
    let data = vec![100, 50, 0, 200, 9, 9, 9, 0, 1, 2, 3, 255, 0, 0, 0, 0];
    let f = FrameRef {
        width: 4,
        height: 1,
        data: &data,
        opaque: false,
        generation: 1,
    };
    let mut scratch = Vec::new();
    let s = f.straight(&mut scratch);
    assert_eq!(&s[0..4], &[128, 64, 0, 200]);
    assert_eq!(&s[4..8], &[0, 0, 0, 0], "transparent pixels become black");
    assert_eq!(&s[8..12], &[1, 2, 3, 255]);
}

#[test]
fn missing_image_gives_a_warning_and_keeps_the_rest() {
    let mut a = comp(Profile::Audience);
    let scene = pb::Scene {
        background: Some(pb::Background {
            color: Some(pb::Color {
                r: 0,
                g: 90,
                b: 0,
                a: None,
            }),
            image_path: "/nonexistent/background.png".into(),
            ..Default::default()
        }),
        ..Default::default()
    };
    let out = a.set_scene(&scene, None, &ctx(Instant::now()));
    assert_eq!(out.warnings.len(), 1);
    assert_eq!(out.warnings[0].code, "image_load_failed");
    assert_eq!(px(&a.frame(), 3, 3), [0, 90, 0, 255]);
}

#[test]
fn stage_clock_redraws_once_per_second_only() {
    let t0 = Instant::now();
    let mut st = comp(Profile::Stage);
    let scene = pb::Scene {
        stage: Some(pb::StageContent {
            show_clock: true,
            timer_end_unix_ms: 1_060_000,
            layout: 2,
            ..Default::default()
        }),
        ..Default::default()
    };
    let mut c = ctx(t0);
    st.set_scene(&scene, None, &c);
    c.wall_unix_ms += 300;
    assert!(!st.tick(&c), "same second: no re-render");
    c.wall_unix_ms += 800;
    assert!(st.tick(&c), "new second: clock and timer change");
}

#[test]
fn scene_json_accepts_scene_and_set_scene() {
    let a = load_scene_json(r#"{"blank": true}"#).unwrap();
    assert!(a.blank);
    let b = load_scene_json(r#"{"sceneId":"1","scene":{"blank":true}}"#).unwrap();
    assert!(b.blank);
    assert!(load_scene_json("{nope").is_err());
}

#[test]
fn prewarm_makes_a_later_set_scene_a_cache_hit_and_changes_no_output() {
    let res = Resources::new(false);
    let target = PrewarmTarget {
        profile: Profile::Audience,
        width: 1280,
        height: 720,
    };
    let scene = {
        let mut s = text_scene();
        let slide = s.slide.as_mut().unwrap();
        slide.text = "Prewarmed placeholder text\nwith a second line\nand a third one".into();
        let style = slide.style.as_mut().unwrap();
        style.outline_width = 0.004;
        style.shadow = Some(pb::Shadow {
            color: None,
            offset: 0.004,
            blur: 0.008,
        });
        s
    };
    let pre = Prewarmer::new(&res).unwrap();
    let mut live = CpuCompositor::new(res.clone(), Profile::Audience, 1280, 720);
    let before = live.frame().generation;

    // Cold reference with a different cache.
    let cold_res = Resources::new(false);
    let mut cold = CpuCompositor::new(cold_res.clone(), Profile::Audience, 1280, 720);
    let cold_out = cold.set_scene(&scene, None, &ctx(Instant::now()));

    pre.submit(vec![scene.clone()], vec![target]);
    assert!(pre.wait_idle(Duration::from_secs(20)));
    assert_eq!(live.frame().generation, before, "prewarm shows nothing");
    assert_eq!(
        res.text_misses(),
        0,
        "the live engine rasterised nothing yet"
    );

    let warm_out = live.set_scene(&scene, None, &ctx(Instant::now()));
    assert_eq!(res.text_misses(), 0, "cache hit");
    assert!(
        warm_out.render_micros * 2 < cold_out.render_micros,
        "warm {} us vs cold {} us",
        warm_out.render_micros,
        cold_out.render_micros
    );
    // Same pixels as a cold render.
    assert_eq!(live.frame().data, cold.frame().data);
}

#[test]
fn a_new_prewarm_replaces_pending_work() {
    let res = Resources::new(false);
    let pre = Prewarmer::new(&res).unwrap();
    let t = PrewarmTarget {
        profile: Profile::Audience,
        width: 640,
        height: 360,
    };
    let scenes: Vec<_> = (0..40)
        .map(|i| {
            let mut s = text_scene();
            s.slide.as_mut().unwrap().text = format!("Placeholder number {i}");
            s
        })
        .collect();
    pre.submit(scenes, vec![t]);
    pre.submit(vec![text_scene()], vec![t]);
    assert!(pre.wait_idle(Duration::from_secs(30)));
    assert!(pre.jobs_done() >= 1);
}
