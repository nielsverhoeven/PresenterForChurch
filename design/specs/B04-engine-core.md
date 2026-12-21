# B04 — Engine core (S3 and layer model)

| | |
|---|---|
| Phase | 2.2 (spike S3), then 3.1 |
| Requirements | R0, R1, R5 |
| Depends on | B01; V-PC-1 (production PC) |
| Design | `05-system.md`; target architecture §2, §3 |

## Goal
`pfc-engine` runs as its own process, receives scenes from C# and shows slides on two screens; a crash is recovered
within 2 s without a black frame.

## Scope
- In: launcher and guard; C ABI + protobuf `engine/v1`; layer model per the single list in `05-system.md`
  (background colour, media placeholder, slide, lower third, announcement, overlay, message; Mask is post-MVP);
  stage layouts (2–3 fixed layouts: current/next text, clock, timer, stage message); copyright/CCLI line on slides
  per theme; text raster with cache (current slide ± 2 ahead); output profiles per output; fade and cut transitions; preview
  ring in shared memory; master output synchronous, other outputs with their own present thread.
- Out: video (B06), NDI (B05), free-form editor.
- Rule: measurements on the production PC are made only outside service times, announced to Niels in advance.

## Acceptance criteria
- [ ] AC1 L1 met on the production PC (p99 ≤ 40 ms, master, independent flip).
- [ ] AC2 L15: `kill` of the engine → picture back ≤ 2 s, last image visible, measured 20×.
- [ ] AC3 Golden frames for song, reading, lower third, stage layouts and the copyright/CCLI line; deviation within tolerance.
- [ ] AC4 CI builds and tests on three operating systems.
- [ ] AC5 PresentMon shows "Hardware: Independent Flip" on the master output (gate).
- [ ] AC6 L2, L9 and L12 measured and reported.
- [ ] AC8 The engine tick is a deadline on a rational frame grid (no sleep-for-remainder); a test under load shows no drift of the grid (A2).
- [ ] AC7 BP21–BP28 and BP33–BP36 are confirmed or adjusted with a measurement report.

## Review by Niels
Crash test with your own eyes; text quality on the audience output screen.
