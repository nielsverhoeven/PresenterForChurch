// SPDX-License-Identifier: GPL-3.0-only
use super::*;
use std::path::PathBuf;
use std::sync::atomic::AtomicBool;
use std::sync::Arc;

const NOW: u64 = 17_980_000_000_000_000;

fn temp_path(name: &str) -> PathBuf {
    let mut p = std::env::temp_dir();
    p.push(format!("pfc-shm-test-{}-{}.ring", name, std::process::id()));
    let _ = std::fs::remove_file(&p);
    p
}

fn layout(w: u32, h: u32, alpha: bool) -> Layout {
    Layout {
        width: w,
        height: h,
        fourcc: if alpha { FOURCC_UYVA } else { FOURCC_UYVY },
        fps_num: 60,
        fps_den: 1,
        slot_count: 3,
    }
}

#[test]
fn layout_sizes() {
    let l = layout(1920, 1080, true);
    assert_eq!(l.frame_bytes(), 1920 * 1080 * 3);
    assert_eq!(l.slot_stride() % 4096, 0);
    assert!(l.slot_stride() >= l.frame_bytes());
    assert_eq!(l.total_bytes(), 4096 + 3 * l.slot_stride());
    assert!(layout(1921, 1080, false).validate().is_err());
    assert!(Layout { slot_count: 2, ..l }.validate().is_err());
}

#[test]
fn header_round_trip_and_offsets() {
    let p = temp_path("header");
    let l = layout(64, 32, true);
    let _w = Writer::open_or_create(&p, l, 42, NOW).unwrap();
    let raw = std::fs::read(&p).unwrap();
    assert_eq!(&raw[0..8], b"PFCSHM01");
    let u32_at = |o: usize| u32::from_le_bytes(raw[o..o + 4].try_into().unwrap());
    assert_eq!(u32_at(off::VERSION), 1);
    assert_eq!(u32_at(off::WIDTH), 64);
    assert_eq!(u32_at(off::FOURCC), 0x4156_5955);
    assert_eq!(u32_at(off::LINE_STRIDE), 128);
    assert_eq!(u32_at(off::ALPHA_MODE), 1);
    assert_eq!(u32_at(off::ENGINE_PID), 42);
    assert_eq!(u32_at(off::READER_SLOTS), NO_SLOT);
    assert_eq!(u32_at(off::READER_SLOTS + 4), NO_SLOT);
    let r = Reader::open(&p).unwrap();
    assert_eq!(*r.layout(), l);
    std::fs::remove_file(&p).unwrap();
}

#[test]
fn reader_rejects_bad_magic() {
    let p = temp_path("magic");
    std::fs::write(&p, vec![0u8; 8192]).unwrap();
    assert!(Reader::open(&p).is_err());
    std::fs::remove_file(&p).unwrap();
}

#[test]
fn publish_and_claim() {
    let p = temp_path("pubclaim");
    let mut w = Writer::open_or_create(&p, layout(4, 2, false), 1, NOW).unwrap();
    let r = Reader::open(&p).unwrap();
    assert!(r.try_claim(0).is_none());
    let s = w.acquire().unwrap();
    w.slot_mut(s).fill(0xAB);
    let seq = w.publish(s, 1000, 7, 1234);
    let c = r.try_claim(0).unwrap();
    assert_eq!(c.slot, s);
    assert_eq!(
        c.info,
        FrameInfo {
            seq,
            timecode: 1000,
            publish_time: 1234,
            grid_index: 7
        }
    );
    assert!(r.frame(c.slot).iter().all(|&b| b == 0xAB));
    assert!(r.try_claim(seq).is_none(), "same frame is not new");
    r.sent(c.slot, 5);
    assert_eq!(w.gateway_heartbeat(), 5);
    std::fs::remove_file(&p).unwrap();
}

#[test]
fn writer_never_picks_latest_inflight_or_claimed_slot() {
    let p = temp_path("exclude");
    let mut w = Writer::open_or_create(&p, layout(4, 2, false), 1, NOW).unwrap();
    let r = Reader::open(&p).unwrap();
    let a = w.acquire().unwrap();
    w.publish(a, 0, 0, 0);
    let ca = r.try_claim(0).unwrap();
    r.sent(ca.slot, 0); // A in flight
    let b = w.acquire().unwrap();
    assert_ne!(b, a);
    w.publish(b, 0, 1, 0);
    let cb = r.try_claim(ca.info.seq).unwrap(); // B claimed, A still in flight
    assert_eq!(cb.slot, b);
    let c = w.acquire().unwrap();
    assert!(c != a && c != b);
    w.publish(c, 0, 2, 0);
    // latest = C, inflight = A, claim = B: no slot free.
    assert!(w.acquire().is_none());
    assert_eq!(w.ring_full_skips(), 1);
    r.sent(cb.slot, 0); // A released
    assert_eq!(w.acquire(), Some(a));
    std::fs::remove_file(&p).unwrap();
}

#[test]
fn engine_restart_continues_the_sequence() {
    let p = temp_path("restart");
    let l = layout(4, 2, true);
    let last = {
        let mut w = Writer::open_or_create(&p, l, 1, NOW).unwrap();
        let s = w.acquire().unwrap();
        w.publish(s, 0, 0, 0);
        let s = w.acquire().unwrap();
        w.publish(s, 0, 1, 0)
    };
    let r = Reader::open(&p).unwrap();
    let c = r.try_claim(0).unwrap();
    r.sent(c.slot, 0);
    let mut w2 = Writer::open_or_create(&p, l, 2, NOW).unwrap();
    let s = w2.acquire().unwrap();
    assert_ne!(
        s, c.slot,
        "restarted engine must respect the in-flight slot"
    );
    let seq = w2.publish(s, 0, 2, 0);
    assert_eq!(seq, last + 1);
    assert_eq!(r.try_claim(c.info.seq).unwrap().info.seq, seq);
    // A different geometry is refused while the gateway is alive (heartbeat 0 s old)…
    r.sent(c.slot, NOW);
    let err = Writer::open_or_create(&p, layout(8, 2, true), 3, NOW + 10)
        .err()
        .unwrap();
    assert_eq!(err.kind(), io::ErrorKind::AddrInUse);
    drop(r);
    // …and starts a fresh ring once the gateway is gone (stale heartbeat).
    let w3 = Writer::open_or_create(&p, layout(8, 2, true), 3, NOW + GATEWAY_STALE_TICKS).unwrap();
    assert_eq!(w3.layout().width, 8);
    assert!(Reader::open(&p).unwrap().try_claim(0).is_none());
    std::fs::remove_file(&p).unwrap();
}

/// Two threads hammer the protocol; every frame the reader claims must be complete and
/// unmodified while it is "in flight" (the writer fills each frame with its seq byte).
#[test]
fn concurrent_writer_and_reader_never_tear() {
    let p = temp_path("concurrent");
    let l = layout(256, 64, true);
    let mut w = Writer::open_or_create(&p, l, 1, NOW).unwrap();
    let r = Reader::open(&p).unwrap();
    let stop = Arc::new(AtomicBool::new(false));
    let stop_w = stop.clone();
    let writer = std::thread::spawn(move || {
        let mut published = 0u64;
        while !stop_w.load(SeqCst) {
            if let Some(s) = w.acquire() {
                let tag = ((published + 1) & 0xFF) as u8;
                w.slot_mut(s).fill(tag);
                published = w.publish(s, published, published, 0);
            } else {
                std::thread::yield_now();
            }
        }
        (published, w.ring_full_skips())
    });
    let mut last = 0u64;
    let mut claims = 0u64;
    let mut inflight: Option<Claimed> = None;
    let start = std::time::Instant::now();
    while start.elapsed() < std::time::Duration::from_millis(1500) {
        if let Some(c) = r.try_claim(last) {
            let tag = (c.info.seq & 0xFF) as u8;
            let f = r.frame(c.slot);
            assert!(
                f.iter().all(|&b| b == tag),
                "torn frame at seq {}",
                c.info.seq
            );
            // The previous in-flight frame must still be intact until `sent`.
            if let Some(prev) = inflight {
                let ptag = (prev.info.seq & 0xFF) as u8;
                assert!(
                    r.frame(prev.slot).iter().all(|&b| b == ptag),
                    "in-flight slot reused"
                );
            }
            r.sent(c.slot, 0);
            inflight = Some(c);
            assert!(c.info.seq > last);
            last = c.info.seq;
            claims += 1;
        }
    }
    stop.store(true, SeqCst);
    let (published, _skips) = writer.join().unwrap();
    assert!(claims > 100, "only {claims} claims");
    assert!(published >= last);
    std::fs::remove_file(&p).unwrap();
}

#[test]
fn bgra_ring_for_the_preview() {
    let p = temp_path("bgra");
    let l = Layout {
        width: 320,
        height: 180,
        fourcc: FOURCC_BGRA,
        fps_num: 10,
        fps_den: 1,
        slot_count: 3,
    };
    assert_eq!(l.frame_bytes(), 320 * 180 * 4);
    assert_eq!(l.line_stride(), 320 * 4);
    assert!(l.has_alpha());
    // Odd widths are fine for BGRA only in principle, but the ring contract keeps width even.
    let mut w = Writer::open_or_create(&p, l, 1, NOW).unwrap();
    let slot = w.acquire().unwrap();
    w.slot_mut(slot)[..4].copy_from_slice(&[10, 20, 30, 255]);
    w.publish(slot, 1, 1, NOW);
    let r = Reader::open(&p).unwrap();
    assert_eq!(r.layout().fourcc, FOURCC_BGRA);
    let c = r.try_claim(0).unwrap();
    assert_eq!(&r.frame(c.slot)[..4], &[10, 20, 30, 255]);
    assert_eq!(r.frame(c.slot).len(), 320 * 180 * 4);
    std::fs::remove_file(&p).unwrap();
}
