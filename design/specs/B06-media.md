# B06 — Media

| | |
|---|---|
| Phase | 2.3 (spike S2), then 3.3 |
| Requirements | R11, R12 |
| Depends on | B04; V-PC-1 (production PC); list of church media files from Niels |
| Design | target architecture §4 |

## Goal
Videos, loops, stills and animations as background or media item, with hardware decode on NVIDIA, Intel and AMD.

## Scope
- In: FFmpeg with hwaccel into wgpu textures (zero-copy where S2 proves it); seamless loops; stills (PNG, JPEG,
  WebP), alpha video; audio to the default output and (optionally) NDI; media catalogue with thumbnails;
  `Pfc.MediaProbe` — a separate helper process that analyses new media, so a corrupt file never reaches the engine.
- Out: camera inputs, PowerPoint.
- Rule: measurements on the production PC are made only outside service times, announced to Niels in advance.

## Acceptance criteria
- [ ] AC1 4K60 H.265 loop without drops (L7, L11) on the production PC.
- [ ] AC2 Preloaded video start ≤ L1 + 1 frame (L5); cold ≤ 150 ms for 1080p H.264 (L6).
- [ ] AC3 Real media files from the church play back (list from Niels).
- [ ] AC4 A corrupt media file is rejected by `Pfc.MediaProbe` without affecting the engine.

## Review by Niels
Media test with your own files on the production PC.
