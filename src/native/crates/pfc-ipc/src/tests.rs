// SPDX-License-Identifier: GPL-3.0-only
use super::v1::*;
use super::*;
use std::io::Cursor;

fn sample_scene() -> ToEngine {
    ToEngine {
        msg: Some(to_engine::Msg::SetScene(SetScene {
            scene_id: 7,
            transition: Some(Transition {
                kind: transition::Kind::Fade as i32,
                duration_ms: 300,
            }),
            scene: Some(Scene {
                slide: Some(TextSlide {
                    text: "First line\nSecond line".into(),
                    footer: "Invented footer".into(),
                    style: Some(TextStyle {
                        size: 0.07,
                        color: Some(Color {
                            r: 255,
                            g: 255,
                            b: 255,
                            a: None,
                        }),
                        ..Default::default()
                    }),
                    ..Default::default()
                }),
                ..Default::default()
            }),
        })),
    }
}

#[test]
fn roundtrip_through_frames() {
    let mut wire = Vec::new();
    let msgs = [
        sample_scene(),
        ToEngine {
            msg: Some(to_engine::Msg::Ping(Ping { nonce: 42 })),
        },
        ToEngine {
            msg: Some(to_engine::Msg::Shutdown(Shutdown {})),
        },
    ];
    for m in &msgs {
        write_message(&mut wire, m).unwrap();
    }
    // The prefix is little-endian.
    let first_len = msgs[0].encoded_len() as u32;
    assert_eq!(&wire[..4], &first_len.to_le_bytes());

    let mut cur = Cursor::new(wire);
    for m in &msgs {
        let got: ToEngine = read_message(&mut cur).unwrap();
        assert_eq!(&got, m);
    }
    assert!(matches!(
        read_message::<ToEngine, _>(&mut cur),
        Err(FrameError::Eof)
    ));
}

#[test]
fn empty_message_is_a_valid_frame() {
    let mut wire = Vec::new();
    write_message(&mut wire, &ToEngine::default()).unwrap();
    assert_eq!(wire, vec![0, 0, 0, 0]);
    let got: ToEngine = read_message(&mut Cursor::new(wire)).unwrap();
    assert_eq!(got.msg, None);
}

#[test]
fn truncated_frames_are_errors_not_eof() {
    let mut wire = Vec::new();
    write_message(&mut wire, &sample_scene()).unwrap();
    // Cut inside the payload.
    let cut = &wire[..wire.len() - 3];
    assert!(matches!(
        read_message::<ToEngine, _>(&mut Cursor::new(cut)),
        Err(FrameError::Io(_))
    ));
    // Cut inside the length prefix.
    assert!(matches!(
        read_message::<ToEngine, _>(&mut Cursor::new(&wire[..2])),
        Err(FrameError::Io(_))
    ));
}

#[test]
fn oversized_length_is_rejected_before_allocating() {
    let wire = (MAX_FRAME_BYTES as u32 + 1).to_le_bytes().to_vec();
    assert!(matches!(
        read_message::<ToEngine, _>(&mut Cursor::new(wire)),
        Err(FrameError::TooLarge(_))
    ));
}

#[test]
fn garbage_payload_is_a_decode_error() {
    let mut wire = vec![3, 0, 0, 0];
    wire.extend_from_slice(&[0xFF, 0xFF, 0xFF]);
    assert!(matches!(
        read_message::<ToEngine, _>(&mut Cursor::new(wire)),
        Err(FrameError::Decode(_))
    ));
}

#[test]
fn reader_handles_one_byte_at_a_time() {
    struct Dribble(Cursor<Vec<u8>>);
    impl std::io::Read for Dribble {
        fn read(&mut self, buf: &mut [u8]) -> std::io::Result<usize> {
            let n = buf.len().min(1);
            self.0.read(&mut buf[..n])
        }
    }
    let mut wire = Vec::new();
    write_message(&mut wire, &sample_scene()).unwrap();
    let got: ToEngine = read_message(&mut Dribble(Cursor::new(wire))).unwrap();
    assert_eq!(got, sample_scene());
}

#[test]
fn json_mapping_uses_proto3_names_and_defaults() {
    let json = r#"{
        "sceneId": "9",
        "transition": {"kind": "FADE", "durationMs": 250},
        "scene": {"slide": {"text": "a\nb", "style": {"halign": "H_LEFT", "color": {"r": 1, "g": 2, "b": 3}}}}
    }"#;
    let s: SetScene = serde_json::from_str(json).unwrap();
    assert_eq!(s.scene_id, 9);
    assert_eq!(s.transition.unwrap().kind, transition::Kind::Fade as i32);
    let style = s.scene.unwrap().slide.unwrap().style.unwrap();
    assert_eq!(style.halign, HAlign::HLeft as i32);
    assert_eq!(style.color.unwrap().a, None);
}

#[test]
fn ready_carries_protocol_version() {
    let r = FromEngine {
        msg: Some(from_engine::Msg::Ready(Ready {
            engine_version: "0.1.0".into(),
            protocol_version: PROTOCOL_VERSION,
        })),
    };
    let mut wire = Vec::new();
    write_message(&mut wire, &r).unwrap();
    let got: FromEngine = read_message(&mut Cursor::new(wire)).unwrap();
    assert_eq!(got, r);
}
