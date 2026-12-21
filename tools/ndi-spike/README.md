<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Spike S1 — NDI output with alpha

Goal (design `specs/B05-ndi-gateway.md`, plan phase 2.1): prove that PfC can send one NDI source with alpha
(UYVA), paced on a rational frame grid, bound to one network card, with no stutter and no black frames when the
engine restarts. The engine is a stand-in: it draws a test pattern on the CPU. The wgpu compositor and the GPU
conversion (B04) replace that later; ring, pacing, timecodes and gateway stay.

```
pfc-engine test-pattern                     Pfc.NdiGateway (NativeAOT)
  deadline pacer on the rational grid         polls the ring (1 ms)
  test pattern (RGBA, straight alpha)         claims the newest slot (lock-free)
  → UYVA, BT.709 limited, alpha-weighted     → NDIlib_send_send_video_async_v2 straight from the slot
  → ring of 3 slots in shared memory  ──►     clock_video = false, timecode = engine grid
     schema/shm/v1.md                         no new frame for 1.5 periods → repeat the last one, on the grid
                                              ndi-config.v1.json per gateway (NIC, discovery server)
```

## What is tested where

| Check | In the cloud / CI | On a Windows PC with NDI |
|---|---|---|
| Colour conversion (BT.709 values, alpha plane layout, chroma weighting) | unit tests | visually (step 4) |
| Pacing: no drift, skips instead of bunching | unit tests; 1080p60 run: wake-up p99 ≤ 40 µs | stats lines (step 3) |
| Ring protocol: no torn or reused frames | two-thread stress test | — |
| Engine restart: repeat, no gap, timecode continues | unit tests; end-to-end with `--dry-run` | step 5 |
| NDI struct layout, runtime loading, config file | contract tests | steps 2–6 |
| Source visible, alpha correct, NIC binding | — | **steps 2–6** |

## Run it on a Windows PC

Prerequisites: [NDI Tools](https://ndi.video/tools/) (installs the NDI 6 runtime and NDI Studio Monitor), Rust
(rustup), the .NET 10 SDK and the C++ build tools (for NativeAOT). Follow the rules for the production PC: only
outside service times, announced in advance.

1. Build: `powershell -File tools\ndi-spike\build-spike.ps1`.
2. Start: `powershell -File tools\ndi-spike\run-spike.ps1`. The gateway prints the NDI runtime version and the
   full source name, for example `MYPC (PFC Stream)`.
3. Every 5 s both processes print a stats line. Expected on an idle PC: engine `grid_skipped=0`,
   `ring_full=0`; gateway `dropped=0`, `repeats=0`, `receivers` = number of open monitors.
4. Open **NDI Studio Monitor**, pick `MYPC (PFC Stream)`, and turn on the checkerboard (Settings > Video > Show
   Checkerboard). Check:
   - The **white and yellow ramps** go smoothly from invisible (left) to solid (right). If they look too bright
     or "glow" in the middle, the receiver treats the alpha as premultiplied (see `schema/shm/v1.md` §4).
   - The **disc** and the **blue lower-third box** have soft edges with no dark or coloured rim.
   - The **sweep bar** moves smoothly, once per second; the frame number counts up without jumps.
5. Engine restart: press Ctrl+C in the engine window only (or kill `pfc-engine.exe` in Task Manager) and start
   it again with the same command. The monitor must keep showing the last frame (no black, no "no source"), and
   continue when the engine is back. The gateway shows `repeats>0` and `dropped=0`.
6. Network card: `run-spike.ps1 -Adapter <IPv4 of the AV network card>`. The source must be visible on that
   network only. With a discovery server: add `-Discovery <host>`.
7. In the streaming software on the stream PC: add the source as an NDI input over a camera image and repeat
   the checks of step 4 (B05 AC7). Note the software and its version for open question V-NDI-2.

Report back: the stats lines of steps 3 and 5, a photo or screenshot of step 4 and step 7, and whether step 6
behaved as expected.

## First run on a Windows PC (2026-12-21)

Windows 11 PC, NDI runtime 6.4.0.2, receiver on the same PC. Alpha arrives and looks right in NDI Studio
Monitor (ramps smooth without glow, soft edges without rims), so straight alpha is confirmed for that receiver.
Idle 30 s at 1080p60 UYVA: engine `grid_skipped=0 ring_full=0`, wake-up p99 ≤ 7 µs, work p50 ≈ 2.7 ms; gateway
`dropped=0`, engine → send p50 ≈ 0.7 ms, p99 ≈ 1.7 ms, send call p99 ≈ 60 µs. Engine restart: last frame stays
up, `dropped=0`. NIC binding: config written, source visible. Short hitches (send call 12–66 ms, a few skipped
frames) appeared only while screenshots were taken on the same PC; to be checked separately in the soak (AC3).

## Limits of this spike

- The conversion runs on the CPU (about 4–6 ms per 1080p frame on a 4-core cloud VM, only the changing rows).
- The gateway polls every 1 ms instead of waiting on an OS event; engine → send p50 ≈ 0.6 ms, p99 ≈ 1.1 ms on the
  cloud VM. The slot event follows with the launcher (B04/S3).
- A different resolution or format needs a restart of both processes (the engine refuses while a gateway
  uses the ring); the launcher (B04) will do that.
- The ring is a temporary file; a pagefile-backed named section follows with the launcher.
- One source per gateway process; three sources at once (AC1) means three engine/gateway pairs for now.
- Not measured yet: L3/L4 with `Pfc.Probe` (B03), the 4-hour soak (AC3), CPU without receivers (AC5).
