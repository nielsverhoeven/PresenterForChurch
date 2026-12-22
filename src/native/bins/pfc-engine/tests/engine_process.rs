// SPDX-License-Identifier: GPL-3.0-only
//! Integration tests that run the real `pfc-engine run` process and talk engine/v1 to it.

use pfc_ipc::v1 as pb;
use pfc_ipc::v1::{from_engine, to_engine};
use pfc_ipc::{read_message, write_message};
use pfc_shm::Reader;
use std::path::PathBuf;
use std::process::{Child, ChildStdin, Command, Stdio};
use std::sync::mpsc::{self, Receiver};
use std::time::{Duration, Instant};

struct Engine {
    child: Child,
    stdin: Option<ChildStdin>,
    rx: Receiver<pb::FromEngine>,
    seen: Vec<pb::FromEngine>,
}

impl Engine {
    fn start(env_remove: &[&str]) -> Self {
        Self::start_with(env_remove, &[])
    }

    fn start_with(env_remove: &[&str], env: &[(&str, &str)]) -> Self {
        let mut cmd = Command::new(env!("CARGO_BIN_EXE_pfc-engine"));
        for (k, v) in env {
            cmd.env(k, v);
        }
        cmd.arg("run")
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::null());
        for k in env_remove {
            cmd.env_remove(k);
        }
        let mut child = cmd.spawn().expect("spawn pfc-engine");
        let stdin = child.stdin.take();
        let mut stdout = child.stdout.take().unwrap();
        let (tx, rx) = mpsc::channel();
        std::thread::spawn(move || {
            // Every byte on stdout must be a valid frame: a stray log line would break this.
            while let Ok(m) = read_message::<pb::FromEngine, _>(&mut stdout) {
                if tx.send(m).is_err() {
                    break;
                }
            }
        });
        Self {
            child,
            stdin,
            rx,
            seen: Vec::new(),
        }
    }

    fn send(&mut self, msg: to_engine::Msg) {
        let m = pb::ToEngine { msg: Some(msg) };
        write_message(self.stdin.as_mut().unwrap(), &m).unwrap();
    }

    /// Waits for a message accepted by `f`; everything received on the way is kept in `seen`.
    fn wait<T>(&mut self, what: &str, mut f: impl FnMut(&from_engine::Msg) -> Option<T>) -> T {
        let end = Instant::now() + Duration::from_secs(10);
        for m in &self.seen {
            if let Some(v) = m.msg.as_ref().and_then(&mut f) {
                return v;
            }
        }
        loop {
            let left = end.saturating_duration_since(Instant::now());
            match self.rx.recv_timeout(left) {
                Ok(m) => {
                    let hit = m.msg.as_ref().and_then(&mut f);
                    self.seen.push(m);
                    if let Some(v) = hit {
                        return v;
                    }
                }
                Err(_) => panic!("timed out waiting for {what}; saw {:?}", self.seen),
            }
        }
    }

    fn wait_ready(&mut self) {
        let v = self.wait("Ready", |m| match m {
            from_engine::Msg::Ready(r) => Some(r.protocol_version),
            _ => None,
        });
        assert_eq!(v, 1);
    }

    fn shutdown(mut self) {
        self.send(to_engine::Msg::Shutdown(pb::Shutdown {}));
        drop(self.stdin.take());
        let status = wait_exit(&mut self.child);
        assert!(status.success(), "exit status {status:?}");
    }
}

impl Drop for Engine {
    fn drop(&mut self) {
        let _ = self.child.kill();
    }
}

fn wait_exit(child: &mut Child) -> std::process::ExitStatus {
    let end = Instant::now() + Duration::from_secs(10);
    loop {
        if let Some(s) = child.try_wait().unwrap() {
            return s;
        }
        assert!(Instant::now() < end, "engine did not exit");
        std::thread::sleep(Duration::from_millis(20));
    }
}

fn ring_path(name: &str) -> PathBuf {
    let mut p = std::env::temp_dir();
    p.push(format!("pfc-engine-it-{name}-{}.ring", std::process::id()));
    let _ = std::fs::remove_file(&p);
    p
}

fn out(
    id: &str,
    w: u32,
    h: u32,
    fps: u32,
    profile: pb::Profile,
    target: pb::output::Target,
) -> pb::Output {
    pb::Output {
        id: id.into(),
        profile: profile as i32,
        width: w,
        height: h,
        fps: Some(pb::Rational { num: fps, den: 1 }),
        target: Some(target),
    }
}

fn ndi(path: &std::path::Path, alpha: bool) -> pb::output::Target {
    pb::output::Target::NdiRing(pb::NdiRing {
        path: path.display().to_string(),
        alpha,
    })
}

fn preview(path: &std::path::Path) -> pb::output::Target {
    pb::output::Target::PreviewRing(pb::PreviewRing {
        path: path.display().to_string(),
    })
}

fn color_scene(r: u32, g: u32, b: u32, text: &str) -> pb::Scene {
    pb::Scene {
        background: Some(pb::Background {
            color: Some(pb::Color { r, g, b, a: None }),
            ..Default::default()
        }),
        slide: (!text.is_empty()).then(|| pb::TextSlide {
            text: text.into(),
            style: Some(pb::TextStyle {
                size: 0.15,
                bold: true,
                ..Default::default()
            }),
            ..Default::default()
        }),
        ..Default::default()
    }
}

fn set_scene(id: u64, scene: pb::Scene, fade_ms: u32) -> to_engine::Msg {
    to_engine::Msg::SetScene(pb::SetScene {
        scene_id: id,
        transition: Some(pb::Transition {
            kind: if fade_ms > 0 {
                pb::transition::Kind::Fade as i32
            } else {
                pb::transition::Kind::Cut as i32
            },
            duration_ms: fade_ms,
        }),
        scene: Some(scene),
    })
}

fn wait_until(what: &str, mut cond: impl FnMut() -> bool) {
    let end = Instant::now() + Duration::from_secs(10);
    while Instant::now() < end {
        if cond() {
            return;
        }
        std::thread::sleep(Duration::from_millis(5));
    }
    panic!("timed out: {what}");
}

#[test]
fn scene_reaches_ndi_and_preview_rings_and_fades() {
    let (ndi_path, pv_path) = (ring_path("ndi"), ring_path("preview"));
    let mut e = Engine::start(&[]);
    e.wait_ready();
    e.send(to_engine::Msg::Configure(pb::Configure {
        outputs: vec![
            out(
                "ndi-audience",
                320,
                180,
                30,
                pb::Profile::Audience,
                ndi(&ndi_path, false),
            ),
            out(
                "preview",
                160,
                90,
                30,
                pb::Profile::Audience,
                preview(&pv_path),
            ),
        ],
        font_dirs: vec![],
    }));
    for id in ["ndi-audience", "preview"] {
        e.wait("RUNNING status", |m| match m {
            from_engine::Msg::OutputStatus(s)
                if s.output_id == id && s.state == pb::OutputState::Running as i32 =>
            {
                Some(())
            }
            _ => None,
        });
    }

    // A cut to blue with text.
    e.send(set_scene(
        1,
        color_scene(0, 0, 255, "First line of the slide"),
        0,
    ));
    let applied = e.wait("SceneApplied 1", |m| match m {
        from_engine::Msg::SceneApplied(s) if s.scene_id == 1 => Some(s.render_micros),
        _ => None,
    });
    assert!(applied > 0);

    let ndi_reader = Reader::open(&ndi_path).unwrap();
    assert_eq!(
        ndi_reader.layout().fourcc,
        pfc_core::color::PixelFormat::FOURCC_UYVY
    );
    assert_eq!(
        (ndi_reader.layout().width, ndi_reader.layout().height),
        (320, 180)
    );
    // Blue, limited range BT.709: U high (Cb ~ 240), Y ~ 32. Later frames carry the text.
    wait_until("blue UYVY frame", || {
        ndi_reader.try_claim(0).is_some_and(|c| {
            let f = ndi_reader.frame(c.slot);
            f[0] > 200 && (28..=36).contains(&f[1])
        })
    });
    let c = ndi_reader.try_claim(0).unwrap();
    let f = ndi_reader.frame(c.slot);
    assert!(
        f.chunks(2).any(|p| p[1] > 200),
        "white text pixels (Y high) somewhere in the frame"
    );
    let rate: pfc_core::FrameRate = "30".parse().unwrap();
    assert_eq!(
        c.info.timecode,
        rate.time_of(c.info.grid_index),
        "frames sit on the grid"
    );

    let pv_reader = Reader::open(&pv_path).unwrap();
    assert_eq!(pv_reader.layout().fourcc, pfc_shm::FOURCC_BGRA);
    assert_eq!(
        pv_reader.layout().fps_num,
        10,
        "preview is clamped to 10 fps"
    );
    wait_until("blue preview", || {
        pv_reader
            .try_claim(0)
            .is_some_and(|c| pv_reader.frame(c.slot)[..4] == [255, 0, 0, 255])
    });

    // Fade to red over 800 ms: the preview must pass through mixed colours, ending pure red.
    e.send(set_scene(2, color_scene(255, 0, 0, ""), 800));
    let mut last_seq = 0;
    let mut saw_mixed = false;
    wait_until("preview ends on red", || {
        if let Some(c) = pv_reader.try_claim(last_seq) {
            last_seq = c.info.seq;
            let px: [u8; 4] = pv_reader.frame(c.slot)[..4].try_into().unwrap();
            if (40..215).contains(&px[0]) && px[2] > 40 {
                saw_mixed = true;
            }
            return px == [0, 0, 255, 255];
        }
        false
    });
    assert!(saw_mixed, "a fade passes through blended frames");

    // Ping/Pong and a clean shutdown.
    e.send(to_engine::Msg::Ping(pb::Ping { nonce: 99 }));
    e.wait("Pong", |m| match m {
        from_engine::Msg::Pong(p) if p.nonce == 99 => Some(()),
        _ => None,
    });
    e.shutdown();
    let _ = std::fs::remove_file(&ndi_path);
    let _ = std::fs::remove_file(&pv_path);
}

#[test]
fn scene_sent_before_configure_is_shown_by_new_outputs() {
    let path = ring_path("early");
    let mut e = Engine::start(&[]);
    e.wait_ready();
    e.send(set_scene(5, color_scene(0, 200, 0, ""), 0));
    e.wait("SceneApplied without outputs", |m| match m {
        from_engine::Msg::SceneApplied(s) if s.scene_id == 5 => Some(()),
        _ => None,
    });
    e.send(to_engine::Msg::Configure(pb::Configure {
        outputs: vec![out("p", 64, 36, 30, pb::Profile::Audience, preview(&path))],
        font_dirs: vec![],
    }));
    let reader = {
        wait_until("ring exists", || Reader::open(&path).is_ok());
        Reader::open(&path).unwrap()
    };
    wait_until("green preview", || {
        reader
            .try_claim(0)
            .is_some_and(|c| reader.frame(c.slot)[..4] == [0, 200, 0, 255])
    });
    e.shutdown();
    let _ = std::fs::remove_file(&path);
}

#[test]
fn stream_profile_ring_carries_alpha() {
    let path = ring_path("stream");
    let mut e = Engine::start(&[]);
    e.wait_ready();
    e.send(to_engine::Msg::Configure(pb::Configure {
        outputs: vec![out(
            "stream",
            320,
            180,
            30,
            pb::Profile::Stream,
            ndi(&path, true),
        )],
        font_dirs: vec![],
    }));
    e.send(set_scene(
        1,
        color_scene(0, 0, 255, "First line of the slide"),
        0,
    ));
    e.wait("SceneApplied", |m| match m {
        from_engine::Msg::SceneApplied(s) if s.scene_id == 1 => Some(()),
        _ => None,
    });
    wait_until("ring exists", || Reader::open(&path).is_ok());
    let reader = Reader::open(&path).unwrap();
    assert_eq!(
        reader.layout().fourcc,
        pfc_core::color::PixelFormat::FOURCC_UYVA
    );
    wait_until("alpha plane with text", || {
        reader.try_claim(0).is_some_and(|c| {
            let a = &reader.frame(c.slot)[320 * 180 * 2..];
            a.contains(&255)
        })
    });
    let c = reader.try_claim(0).unwrap();
    let alpha = &reader.frame(c.slot)[320 * 180 * 2..];
    assert_eq!(alpha[0], 0, "corner is transparent");
    assert!(alpha.iter().filter(|&&a| a == 0).count() > alpha.len() / 2);
    e.shutdown();
    let _ = std::fs::remove_file(&path);
}

#[test]
fn invalid_outputs_fail_individually_and_the_rest_keeps_running() {
    let good = ring_path("good");
    let mut e = Engine::start(&[]);
    e.wait_ready();
    e.send(to_engine::Msg::Configure(pb::Configure {
        outputs: vec![
            out(
                "odd",
                321,
                180,
                30,
                pb::Profile::Audience,
                ndi(&ring_path("odd"), false),
            ),
            out("good", 64, 36, 30, pb::Profile::Audience, ndi(&good, false)),
        ],
        font_dirs: vec!["/definitely/not/a/folder".into()],
    }));
    e.wait("FAILED for the odd-width output", |m| match m {
        from_engine::Msg::OutputStatus(s)
            if s.output_id == "odd" && s.state == pb::OutputState::Failed as i32 =>
        {
            Some(())
        }
        _ => None,
    });
    e.wait("font_dir error", |m| match m {
        from_engine::Msg::Error(err) if err.code == "font_dir" => Some(()),
        _ => None,
    });
    e.wait("RUNNING for the good output", |m| match m {
        from_engine::Msg::OutputStatus(s)
            if s.output_id == "good" && s.state == pb::OutputState::Running as i32 =>
        {
            Some(())
        }
        _ => None,
    });
    e.shutdown();
    let _ = std::fs::remove_file(&good);
}

#[test]
fn stdin_eof_means_the_parent_died_and_the_engine_exits() {
    let mut e = Engine::start(&[]);
    e.wait_ready();
    drop(e.stdin.take());
    let status = wait_exit(&mut e.child);
    assert!(status.success(), "exit status {status:?}");
}

/// Without a display server the screen output fails with an OutputStatus, and the ring output
/// next to it keeps working. (Only meaningful where "no display" can be arranged.)
#[cfg(all(unix, not(target_os = "macos")))]
#[test]
fn screen_output_without_a_display_reports_failure_and_keeps_running() {
    let path = ring_path("headless");
    let mut e = Engine::start(&["DISPLAY", "WAYLAND_DISPLAY", "WAYLAND_SOCKET"]);
    e.wait_ready();
    e.send(to_engine::Msg::Configure(pb::Configure {
        outputs: vec![
            out(
                "screen",
                640,
                360,
                60,
                pb::Profile::Audience,
                pb::output::Target::Display(pb::Display {
                    monitor_index: 0,
                    fullscreen: true,
                    windowed_debug: false,
                    monitor_rect: None,
                    monitor_name: String::new(),
                    monitor_layout: vec![],
                }),
            ),
            out("ring", 64, 36, 30, pb::Profile::Audience, ndi(&path, false)),
        ],
        font_dirs: vec![],
    }));
    let message = e.wait("FAILED for the screen", |m| match m {
        from_engine::Msg::OutputStatus(s)
            if s.output_id == "screen" && s.state == pb::OutputState::Failed as i32 =>
        {
            Some(s.message.clone())
        }
        _ => None,
    });
    assert!(message.contains("no display"), "{message}");
    e.send(set_scene(1, color_scene(0, 0, 255, ""), 0));
    e.wait("SceneApplied with only the ring running", |m| match m {
        from_engine::Msg::SceneApplied(s) if s.scene_id == 1 => Some(()),
        _ => None,
    });
    wait_until("ring frames", || {
        Reader::open(&path).is_ok_and(|r| r.try_claim(0).is_some())
    });
    e.shutdown();
    let _ = std::fs::remove_file(&path);
}

fn applied_micros(e: &mut Engine, id: u64) -> u64 {
    e.wait("SceneApplied", |m| match m {
        from_engine::Msg::SceneApplied(s) if s.scene_id == id => Some(s.render_micros),
        _ => None,
    })
}

#[test]
fn prewarm_makes_set_scene_fast_and_scene_applied_follows_the_cue_immediately() {
    let (ndi_path, pv_path) = (ring_path("pw-ndi"), ring_path("pw-pv"));
    let mut e = Engine::start(&[]);
    e.wait_ready();
    e.send(to_engine::Msg::Configure(pb::Configure {
        outputs: vec![
            out(
                "ndi",
                1920,
                1080,
                30,
                pb::Profile::Audience,
                ndi(&ndi_path, false),
            ),
            out("pv", 480, 270, 10, pb::Profile::Audience, preview(&pv_path)),
        ],
        font_dirs: vec![],
    }));
    let text = "Placeholder first line of a slide with some more words in it\n\
        Placeholder second line of a slide with some more words in it\n\
        Placeholder third line of a slide with some more words in it\n\
        Placeholder fourth line of a slide with some more words in it";
    let styled = |suffix: &str| {
        let mut s = color_scene(10, 20, 30, &format!("{text} {suffix}"));
        let style = s.slide.as_mut().unwrap().style.as_mut().unwrap();
        style.outline_width = 0.004;
        style.shadow = Some(pb::Shadow {
            color: None,
            offset: 0.004,
            blur: 0.008,
        });
        s
    };
    let (cold_scene, warm_scene) = (styled("cold"), styled("warm"));

    // Cold reference, and the time from the cue to SceneApplied as the engine reports it.
    let t0 = Instant::now();
    e.send(set_scene(1, cold_scene, 0));
    let cold = applied_micros(&mut e, 1);
    let cue_to_ready = t0.elapsed();

    e.send(to_engine::Msg::Prewarm(pb::Prewarm {
        scenes: vec![warm_scene.clone()],
    }));
    // The job rasterises for two output sizes on a thread that yields; give it a generous
    // multiple of the cold time (debug builds are slow). The ratio below is generous too.
    std::thread::sleep(
        Duration::from_micros(cold * 6).clamp(Duration::from_secs(3), Duration::from_secs(60)),
    );
    e.send(set_scene(2, warm_scene, 0));
    let warm = applied_micros(&mut e, 2);
    eprintln!(
        "timing: cold SetScene {cold} us, prewarmed {warm} us, cue -> SceneApplied (cold) {:?}",
        cue_to_ready
    );
    assert!(
        warm * 2 < cold,
        "prewarmed {warm} us should be far below cold {cold} us"
    );
    e.shutdown();
    let _ = std::fs::remove_file(&ndi_path);
    let _ = std::fs::remove_file(&pv_path);
}

#[test]
fn ready_reports_the_build_version() {
    let mut e = Engine::start(&[]);
    let v = e.wait("Ready", |m| match m {
        from_engine::Msg::Ready(r) => Some(r.engine_version.clone()),
        _ => None,
    });
    assert!(!v.is_empty());
    let out = Command::new(env!("CARGO_BIN_EXE_pfc-engine"))
        .arg("--version")
        .output()
        .unwrap();
    assert!(String::from_utf8_lossy(&out.stdout).contains(&v));
    e.shutdown();
}

/// The `nth` monitor list the engine sends (0 = the one right after Ready).
#[cfg(all(unix, not(target_os = "macos")))]
fn monitors_of(e: &mut Engine, nth: usize) -> Vec<pb::MonitorInfo> {
    let mut count = 0;
    e.wait("Monitors", |m| match m {
        from_engine::Msg::Monitors(list) => {
            count += 1;
            (count > nth).then(|| list.monitors.clone())
        }
        _ => None,
    })
}

/// The engine reports its monitor list after Ready and again on request, also without a display.
#[cfg(all(unix, not(target_os = "macos")))]
#[test]
fn monitors_are_reported_after_ready_and_on_request_even_without_a_display() {
    let mut e = Engine::start(&["DISPLAY", "WAYLAND_DISPLAY", "WAYLAND_SOCKET"]);
    e.wait_ready();
    assert!(monitors_of(&mut e, 0).is_empty());
    e.send(to_engine::Msg::ListMonitors(pb::ListMonitors {}));
    assert!(monitors_of(&mut e, 1).is_empty());
    e.shutdown();
}

/// A private X server for tests that need windows. `None` when Xvfb is not installed.
#[cfg(all(unix, not(target_os = "macos")))]
struct XServer {
    child: Child,
    display: String,
}

#[cfg(all(unix, not(target_os = "macos")))]
impl XServer {
    fn start() -> Option<Self> {
        let num = 600 + (std::process::id() % 300);
        let display = format!(":{num}");
        let child = Command::new("Xvfb")
            .args([&display, "-screen", "0", "1280x720x24", "-nolisten", "tcp"])
            .stdout(Stdio::null())
            .stderr(Stdio::null())
            .spawn()
            .ok()?;
        let sock = format!("/tmp/.X11-unix/X{num}");
        let end = Instant::now() + Duration::from_secs(10);
        while !std::path::Path::new(&sock).exists() {
            if Instant::now() > end {
                return None;
            }
            std::thread::sleep(Duration::from_millis(50));
        }
        Some(Self { child, display })
    }
}

#[cfg(all(unix, not(target_os = "macos")))]
impl Drop for XServer {
    fn drop(&mut self) {
        let _ = self.child.kill();
        let _ = self.child.wait();
    }
}

/// An audience screen never falls back to another monitor: a missing one is FAILED "monitor N
/// not present", also when its index names a monitor that exists (the list is renumbered when a
/// monitor is unplugged); the right rectangle of the real monitor opens the window.
#[cfg(all(unix, not(target_os = "macos")))]
#[test]
fn a_missing_monitor_fails_instead_of_falling_back_and_a_matching_one_opens() {
    let Some(x) = XServer::start() else {
        eprintln!("skipped: Xvfb not installed");
        return;
    };
    let mut e = Engine::start_with(
        &["WAYLAND_DISPLAY", "WAYLAND_SOCKET"],
        &[("DISPLAY", &x.display)],
    );
    e.wait_ready();
    let monitors = monitors_of(&mut e, 0);
    assert_eq!(
        monitors.len(),
        1,
        "the engine found no monitor on the private X server; its display backend needs \
         libxkbcommon-x11 on Linux: {monitors:?}"
    );
    let m = monitors[0].clone();
    assert!(m.primary && m.width == 1280 && m.height == 720, "{m:?}");

    let screen = |monitor_index: i32, rect: Option<pb::MonitorRect>| {
        out(
            "screen",
            640,
            360,
            30,
            pb::Profile::Audience,
            pb::output::Target::Display(pb::Display {
                monitor_index,
                fullscreen: false,
                windowed_debug: false,
                monitor_rect: rect,
                monitor_name: String::new(),
                monitor_layout: vec![],
            }),
        )
    };
    // The chosen monitor is gone (unknown rectangle) and its index now names the only monitor
    // left, the operator's own: nothing may open there.
    e.send(to_engine::Msg::Configure(pb::Configure {
        outputs: vec![screen(
            0,
            Some(pb::MonitorRect {
                x: 5000,
                y: 0,
                width: 1920,
                height: 1080,
            }),
        )],
        font_dirs: vec![],
    }));
    let message = e.wait("FAILED monitor not present", |m| match m {
        from_engine::Msg::OutputStatus(s)
            if s.output_id == "screen" && s.state == pb::OutputState::Failed as i32 =>
        {
            Some(s.message.clone())
        }
        _ => None,
    });
    assert_eq!(message, "monitor 0 not present");

    // The monitor's own rectangle matches even with a wrong index.
    e.send(to_engine::Msg::Configure(pb::Configure {
        outputs: vec![screen(
            7,
            Some(pb::MonitorRect {
                x: m.x,
                y: m.y,
                width: m.width,
                height: m.height,
            }),
        )],
        font_dirs: vec![],
    }));
    e.wait("RUNNING by rectangle", |msg| match msg {
        from_engine::Msg::OutputStatus(s)
            if s.output_id == "screen" && s.state == pb::OutputState::Running as i32 =>
        {
            Some(())
        }
        _ => None,
    });
    e.shutdown();
}
