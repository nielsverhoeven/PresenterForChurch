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
fn stream_slide_replaces_the_slide_on_the_stream_only() {
    let now = Instant::now();
    let render = |profile, scene: &pb::Scene| {
        let mut c = comp(profile);
        c.set_scene(scene, None, &ctx(now));
        c.frame().data.to_vec()
    };
    let plain = text_scene();
    let mut own = text_scene();
    let mut fewer = own.slide.clone().unwrap();
    fewer.text = "Only this".into();
    own.stream_slide = Some(fewer.clone());
    let mut only = text_scene();
    only.slide = Some(fewer);

    assert_eq!(
        render(Profile::Audience, &own),
        render(Profile::Audience, &plain)
    );
    assert_ne!(
        render(Profile::Stream, &own),
        render(Profile::Stream, &plain)
    );
    assert_eq!(
        render(Profile::Stream, &own),
        render(Profile::Stream, &only)
    );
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

// ---------------------------------------------------------------------------------------------
// Image cache and logo screen
// ---------------------------------------------------------------------------------------------

fn write_png(name: &str, w: u32, h: u32, rgba: [u8; 4]) -> std::path::PathBuf {
    let mut p = std::env::temp_dir();
    p.push(format!("pfc-render-test-{}-{name}.png", std::process::id()));
    image::RgbaImage::from_pixel(w, h, image::Rgba(rgba))
        .save(&p)
        .unwrap();
    p
}

fn rgb_color(r: u32, g: u32, b: u32) -> Option<pb::Color> {
    Some(pb::Color { r, g, b, a: None })
}

#[test]
fn an_image_is_decoded_once_even_when_many_threads_ask_at_the_same_time() {
    let path = write_png("once", 400, 300, [10, 200, 30, 255]);
    let res = Resources::new(false);
    std::thread::scope(|s| {
        for _ in 0..8 {
            s.spawn(|| {
                let c = CpuCompositor::new(res.clone(), Profile::Audience, 320, 180);
                let mut c = c;
                let scene = pb::Scene {
                    background: Some(pb::Background {
                        image_path: path.to_string_lossy().into(),
                        ..Default::default()
                    }),
                    ..Default::default()
                };
                let out = c.set_scene(&scene, None, &ctx(Instant::now()));
                assert!(out.warnings.is_empty(), "{:?}", out.warnings);
                assert_eq!(px(&c.frame(), 5, 5), [10, 200, 30, 255]);
            });
        }
    });
    let (decodes, scales, _) = res.image_stats();
    assert_eq!(decodes, 1, "one decode for eight threads");
    assert_eq!(scales, 1, "one scaled copy for eight threads");
    // Another output size reuses the decoded source.
    let mut c = CpuCompositor::new(res.clone(), Profile::Audience, 640, 360);
    c.set_scene(
        &pb::Scene {
            background: Some(pb::Background {
                image_path: path.to_string_lossy().into(),
                ..Default::default()
            }),
            ..Default::default()
        },
        None,
        &ctx(Instant::now()),
    );
    let (decodes, scales, _) = res.image_stats();
    assert_eq!((decodes, scales), (1, 2));
    let _ = std::fs::remove_file(path);
}

#[test]
fn a_replaced_file_is_decoded_again() {
    let path = write_png("replace", 64, 64, [200, 0, 0, 255]);
    let res = Resources::new(false);
    let scene = pb::Scene {
        background: Some(pb::Background {
            image_path: path.to_string_lossy().into(),
            ..Default::default()
        }),
        ..Default::default()
    };
    let mut c = CpuCompositor::new(res.clone(), Profile::Audience, 64, 36);
    c.set_scene(&scene, None, &ctx(Instant::now()));
    assert_eq!(px(&c.frame(), 2, 2), [200, 0, 0, 255]);
    // Different size => different stamp even within the same mtime tick; wait for the
    // once-per-second metadata check.
    image::RgbaImage::from_pixel(80, 80, image::Rgba([0, 0, 200, 255]))
        .save(&path)
        .unwrap();
    std::thread::sleep(Duration::from_millis(1200));
    c.set_scene(&scene, None, &ctx(Instant::now()));
    assert_eq!(px(&c.frame(), 2, 2), [0, 0, 200, 255]);
    assert_eq!(res.image_stats().0, 2);
    let _ = std::fs::remove_file(path);
}

#[test]
fn missing_and_corrupt_images_render_as_no_image_with_one_warning_each() {
    let mut bad = std::env::temp_dir();
    bad.push(format!(
        "pfc-render-test-{}-corrupt.png",
        std::process::id()
    ));
    std::fs::write(&bad, b"\x89PNG\r\n\x1a\nthis is not a png at all").unwrap();
    let mut empty = std::env::temp_dir();
    empty.push(format!("pfc-render-test-{}-empty.jpg", std::process::id()));
    std::fs::write(&empty, b"").unwrap();
    let mut c = comp(Profile::Audience);
    for path in [
        bad.to_string_lossy().to_string(),
        empty.to_string_lossy().to_string(),
        "/nonexistent/x.png".to_string(),
        std::env::temp_dir().to_string_lossy().to_string(), // a directory
    ] {
        let scene = pb::Scene {
            background: Some(pb::Background {
                color: rgb_color(0, 90, 0),
                image_path: path.clone(),
                ..Default::default()
            }),
            ..Default::default()
        };
        let t = Instant::now();
        let out = c.set_scene(&scene, None, &ctx(t));
        assert_eq!(out.warnings.len(), 1, "{path}");
        assert_eq!(out.warnings[0].code, "image_load_failed");
        assert_eq!(
            px(&c.frame(), 3, 3),
            [0, 90, 0, 255],
            "falls back to the colour"
        );
        assert!(t.elapsed() < Duration::from_secs(2));
    }
    let _ = std::fs::remove_file(bad);
    let _ = std::fs::remove_file(empty);
}

#[test]
fn the_image_cache_is_bounded_in_bytes() {
    let path = write_png("bound", 320, 180, [1, 2, 3, 255]);
    let cache = crate::images::ImageCache::with_limit(600 * 1024);
    for w in [100u32, 120, 140, 160, 180, 200, 220, 240] {
        let p = cache
            .fitted(&path, w, w / 2, pb::ImageFit::Stretch)
            .unwrap();
        assert!(p.pixmap.width() == w);
        assert!(
            cache.bytes() <= 600 * 1024 + 320 * 180 * 4,
            "{}",
            cache.bytes()
        );
    }
    assert_eq!(
        cache.decodes(),
        1,
        "the source stays cached while copies are evicted"
    );
    let _ = std::fs::remove_file(path);
}

#[test]
fn prewarm_decodes_and_scales_images_so_that_the_live_scene_is_a_cache_hit() {
    let path = write_png("prewarm", 400, 300, [90, 90, 200, 255]);
    let res = Resources::new(false);
    let scene = pb::Scene {
        background: Some(pb::Background {
            image_path: path.to_string_lossy().into(),
            ..Default::default()
        }),
        announcement: Some(pb::Announcement {
            image_path: path.to_string_lossy().into(),
            ..Default::default()
        }),
        ..Default::default()
    };
    let pre = Prewarmer::new(&res).unwrap();
    pre.submit(
        vec![scene.clone()],
        vec![PrewarmTarget {
            profile: Profile::Audience,
            width: 320,
            height: 180,
        }],
    );
    assert!(pre.wait_idle(Duration::from_secs(10)));
    let before = res.image_stats();
    assert_eq!(before.0, 1, "decoded by the prewarm thread");
    let mut c = CpuCompositor::new(res.clone(), Profile::Audience, 320, 180);
    c.set_scene(&scene, None, &ctx(Instant::now()));
    assert_eq!(res.image_stats().0, before.0, "no decode on the live path");
    assert_eq!(res.image_stats().1, before.1, "no scaling on the live path");
    let _ = std::fs::remove_file(path);
}

fn logo_scene(logo: &str) -> pb::Scene {
    pb::Scene {
        background: Some(pb::Background {
            color: rgb_color(0, 0, 120),
            ..Default::default()
        }),
        slide: text_scene().slide,
        lower_third: Some(pb::LowerThird {
            title: "Hidden".into(),
            ..Default::default()
        }),
        announcement: Some(pb::Announcement {
            text: "Hidden".into(),
            ..Default::default()
        }),
        overlay: Some(pb::Overlay {
            logo_visible: true,
            logo_path: logo.into(),
        }),
        stage: text_scene().stage,
        ..Default::default()
    }
}

#[test]
fn logo_screen_shows_the_logo_centred_on_the_background_colour_and_hides_the_text() {
    let path = write_png("logo", 200, 100, [255, 0, 0, 255]);
    let mut a = comp(Profile::Audience);
    let out = a.set_scene(
        &logo_scene(&path.to_string_lossy()),
        None,
        &ctx(Instant::now()),
    );
    assert!(out.warnings.is_empty());
    let f = a.frame();
    assert_eq!(
        px(&f, 4, 4),
        [0, 0, 120, 255],
        "background colour in the corner"
    );
    assert_eq!(px(&f, 160, 90), [255, 0, 0, 255], "logo in the centre");
    // Contain with a 10 % margin: 320x180 minus margins = 256x144; a 2:1 logo is 256x128.
    assert_eq!(px(&f, 160, 90 - 60), [255, 0, 0, 255]);
    assert_eq!(
        px(&f, 160, 90 - 70),
        [0, 0, 120, 255],
        "above the logo: background"
    );
    assert_eq!(
        px(&f, 30, 90),
        [0, 0, 120, 255],
        "left of the logo (margin): background"
    );
    let _ = std::fs::remove_file(path);
}

#[test]
fn logo_screen_without_a_logo_image_is_the_plain_background() {
    let mut a = comp(Profile::Audience);
    let out = a.set_scene(&logo_scene(""), None, &ctx(Instant::now()));
    assert!(out.warnings.is_empty());
    let f = a.frame();
    let first = px(&f, 0, 0);
    assert_eq!(first, [0, 0, 120, 255]);
    assert!(
        f.data.chunks_exact(4).all(|p| p == first),
        "no text anywhere"
    );
}

#[test]
fn logo_screen_is_transparent_on_stream_and_does_not_touch_stage() {
    let mut s = comp(Profile::Stream);
    s.set_scene(
        &logo_scene("/nonexistent/logo.png"),
        None,
        &ctx(Instant::now()),
    );
    assert!(s.frame().data.iter().all(|&b| b == 0));
    let mut st = comp(Profile::Stage);
    st.set_scene(&logo_scene(""), None, &ctx(Instant::now()));
    let mut plain = comp(Profile::Stage);
    let mut no_logo = logo_scene("");
    no_logo.overlay = None;
    plain.set_scene(&no_logo, None, &ctx(Instant::now()));
    assert_eq!(st.frame().data, plain.frame().data);
}

fn block_scene(blocks: Vec<pb::Block>) -> pb::Scene {
    let mut s = text_scene();
    let slide = s.slide.as_mut().unwrap();
    slide.use_blocks = true;
    slide.blocks = blocks;
    s
}

fn red_block() -> pb::Block {
    pb::Block {
        x: 0.25,
        y: 0.25,
        width: 0.5,
        height: 0.5,
        fill: Some(pb::Color {
            r: 200,
            g: 0,
            b: 0,
            a: None,
        }),
        ..Default::default()
    }
}

#[test]
fn blocks_replace_the_text_of_the_slide() {
    let now = Instant::now();
    let mut s = comp(Profile::Stream);
    s.set_scene(&block_scene(vec![]), None, &ctx(now));
    assert!(s.frame().data.iter().all(|v| *v == 0), "nothing is drawn");
    s.set_scene(&block_scene(vec![red_block()]), None, &ctx(now));
    assert_eq!(px(&s.frame(), 160, 90), [200, 0, 0, 255]);
    assert_eq!(px(&s.frame(), 70, 90), [0, 0, 0, 0]);
}

#[test]
fn an_audience_only_block_is_not_on_the_stream() {
    let now = Instant::now();
    let scene = block_scene(vec![pb::Block {
        audience_only: true,
        ..red_block()
    }]);
    let mut a = comp(Profile::Audience);
    a.set_scene(&scene, None, &ctx(now));
    assert_eq!(px(&a.frame(), 160, 90), [200, 0, 0, 255]);
    let mut s = comp(Profile::Stream);
    s.set_scene(&scene, None, &ctx(now));
    assert_eq!(px(&s.frame(), 160, 90), [0, 0, 0, 0]);
}

#[test]
fn a_block_with_impossible_numbers_does_no_harm() {
    let now = Instant::now();
    let mut a = comp(Profile::Audience);
    let blocks = vec![
        pb::Block {
            x: f32::NAN,
            width: f32::INFINITY,
            ..red_block()
        },
        pb::Block {
            width: 1e9,
            height: 1e9,
            corner_radius: 1e9,
            border_width: 1e9,
            ..red_block()
        },
        pb::Block {
            width: -1.0,
            ..red_block()
        },
    ];
    a.set_scene(&block_scene(blocks), None, &ctx(now));
    assert_eq!(a.frame().width, 320);
}

#[test]
fn a_missing_picture_in_a_block_is_reported() {
    let mut a = comp(Profile::Audience);
    let scene = block_scene(vec![pb::Block {
        image_path: "/does/not/exist.png".into(),
        ..red_block()
    }]);
    let out = a.set_scene(&scene, None, &ctx(Instant::now()));
    assert_eq!(out.warnings[0].code, "image_load_failed");
}

/// An 8 x 8 lossless WebP picture in one green.
const GREEN_WEBP: [u8; 36] = [
    82, 73, 70, 70, 28, 0, 0, 0, 87, 69, 66, 80, 86, 80, 56, 76, 15, 0, 0, 0, 47, 7, 192, 1, 0, 7,
    80, 208, 136, 254, 7, 34, 162, 255, 1, 0,
];

#[test]
fn a_webp_picture_with_round_corners_covers_its_block_only() {
    let path = std::env::temp_dir().join(format!("pfc-green-{}.webp", std::process::id()));
    std::fs::write(&path, GREEN_WEBP).unwrap();
    let mut a = comp(Profile::Stream);
    let scene = block_scene(vec![pb::Block {
        image_path: path.to_string_lossy().into_owned(),
        image_fit: pb::ImageFit::Stretch as i32,
        fill: None,
        corner_radius: 0.2,
        ..red_block()
    }]);
    let out = a.set_scene(&scene, None, &ctx(Instant::now()));
    std::fs::remove_file(&path).ok();
    assert!(out.warnings.is_empty());
    // The block is 80..240 x 45..135 on the 320 x 180 output.
    assert_eq!(px(&a.frame(), 160, 90), [0, 160, 0, 255]);
    assert_eq!(px(&a.frame(), 160, 46), [0, 160, 0, 255]);
    assert_eq!(px(&a.frame(), 81, 46), [0, 0, 0, 0], "the corner is round");
    assert_eq!(px(&a.frame(), 78, 90), [0, 0, 0, 0]);
}

#[test]
fn a_transparent_block_keeps_its_place_and_fades_as_a_whole() {
    let mut a = comp(Profile::Audience);
    let block = pb::Block {
        transparency: 0.5,
        border_width: 0.1,
        border_color: Some(pb::Color {
            r: 200,
            g: 0,
            b: 0,
            a: None,
        }),
        ..red_block()
    };
    // The second one is partly outside the output.
    let outside = pb::Block {
        x: 0.9,
        y: -0.1,
        width: 0.3,
        height: 0.3,
        ..block.clone()
    };
    a.set_scene(
        &block_scene(vec![block, outside]),
        None,
        &ctx(Instant::now()),
    );
    let middle = px(&a.frame(), 160, 90);
    assert!((99..=101).contains(&middle[0]), "{middle:?}");
    // The border lies on the fill; it does not make the edge darker.
    assert_eq!(px(&a.frame(), 82, 90), middle);
    assert_eq!(px(&a.frame(), 318, 2), middle);
    assert_eq!(px(&a.frame(), 78, 90)[0], 0);
}
