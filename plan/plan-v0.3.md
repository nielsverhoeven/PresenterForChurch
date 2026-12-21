# Presenter for Church plan — version 0.3 (build order)

*03-11-2026. Replaces an earlier plan version (v0.2, archived privately). This plan says **what** gets built and **in what
order**, and what Niels reviews at each step. No hours, money or calendar: Niels decides, Claude builds
with agents, Niels reviews (`decisions.md`, session 3).*

*Basis: `requirements.md` (R0–R13), `decisions.md`, `analysis/target-architecture.md` v1.1 (the technology), and
earlier analysis (archived privately).*

> **Note (21-12-2026):** Niels decided that an earlier plan to start from an existing open-source package is
> dropped: no fork and no bridge phase (`decisions.md`, 21-12-2026). Phase 1 (first Sunday on a bridge
> package) and the other references to a bridge or fallback below are therefore superseded. The legacy
> presentation system keeps running the services until PfC has proven itself in shadow services (assumption, to be confirmed by Niels). The plan will be
> revised once the design in `design/` is agreed.

## Goal

One product, **Presenter for Church (PfC)**: a .NET app with a Rust engine that runs a regular service at the
pilot site completely without the legacy presentation system (O4 in the target architecture). (Superseded
21-12-2026: the earlier bridge plan is dropped.)

Production on Windows; macOS (arm64) and Linux are built along and smoke-tested (BP30).

## Architecture (short; in full in `analysis/target-architecture.md`)

- `pfc-engine` (Rust, separate process): wgpu compositor, text rasteriser, FFmpeg with hardware decode, audio,
  screen outputs, asynchronous readback for NDI. No frame crosses the boundary into C#.
- `Pfc.*` (.NET 10, C#): domain, storage (SQLite), import, show logic, Avalonia control UI,
  ASP.NET Core server, later MAUI. Boundary: C-ABI of ±10 functions with a protobuf schema.
- `Pfc.NdiGateway` (C# NativeAOT), one process per NIC: sending and receiving NDI (R3, R6).
- `pfc-launcher` + `pfc-guard`: starting, supervising, holding the last picture on restart.
- `Pfc.Probe`: measurement harness for R0 (cue→screen, cue→NDI, drops), present from the start.

## Build order

Each step delivers something that Niels can review himself. Steps within a phase run in parallel where
possible (agents); the phases follow each other.

### Phase 0 — Foundation and facts

| # | What | Niels reviews / delivers |
|---|---|---|
| 0.1 | Set up the code layout in this repository: Cargo workspace, `Pfc.sln`, CI on Windows/Linux (macOS nightly), SPDX `GPL-3.0-only`, `REUSE.toml` with the additional permission for gateway/probe/NDI interop (BP29), `NOTICE` | Green CI; licence set-up |
| 0.2 | `Pfc.Import`: legacy database (SQLite song database with RTF lyrics) → the PfC library (SQLite), including CCLI number and NL section labels | Delivers a copy of the real legacy data folder (encrypted, outside every repo); reviews the imported songs |
| 0.3 | `Pfc.Probe` v0 and baseline measurement on the production PC: the legacy system (fps, drops, cue→NDI, CPU/GPU) | Designates the production PC (GPU, Windows build); reads the measurement report |
| 0.4 | Inventory of current usage with the team (PowerPoint, media, lower thirds, stage, outputs, 59.94/60 Hz, NICs) | Delivers the answers; thereby decides BP38 (PowerPoint) and the stage content |
| 0.5 | Licences: apply for NBV21 and HSV (application-independent, projection and streaming, form of delivery), English translation, CCLI questions; CCLI copyright line (BP42) | Sends the applications |
| 0.6 | Superseded (21-12-2026): was a test set-up of the interim package on a practice PC | Approves the test set-up |

### Phase 1 — First Sunday on a bridge package (superseded)

| # | What | Niels reviews |
|---|---|---|
| 1.1 | Shadow services on the bridge package, songs via `Pfc.Import`, Bibles loaded, NDI outputs as now | Run sheet and shadow service |
| 1.2 | CCLI line on the screen (working arrangement or own implementation) | Compliance |
| 1.3 | First real service; legacy system as fallback; then legacy system off | Go per service |

### Phase 2 — Architecture proof (starts in parallel with phase 1)

| # | What | Niels reviews |
|---|---|---|
| 2.1 | **S1** Engine → gateway → NDI: Rust engine via the C-ABI, GPU-UYVY, readback ring, two gateways on two NICs, text choice (Parley or skia-safe), measured with `Pfc.Probe` against norms L1–L17 | Latency figures on the production PC; text quality on the screen |
| 2.2 | **S3** Shell ↔ core: launcher, engine as a separate process, protobuf over the pipe, preview in shared memory, two screens, crash recovery, CI on three OSes | Crash test with own eyes; restart ≤ 2 s |
| 2.3 | **S2** Zero-copy hardware decode to wgpu (NVIDIA, Intel, AMD), 4K60 H.265 loop without drops | Video test on the production PC |
| 2.4 | Confirm BP21–BP28, BP33–BP36 on the basis of the measurements | Short decision per point |

### Phase 3 — The .NET app, building block by building block

Order: first everything that produces picture, then content and control, then the edges.

| # | Building block | Requirements | Niels reviews |
|---|---|---|---|
| 3.1 | Engine: layer model (background, media, slide, lower third, messages, mask), output profiles per output, transitions, colour management SDR | R0, R1, R5, R11 | Golden frames against reference renders |
| 3.2 | Outputs: HDMI screens (master synchronous, others with their own present thread), NDI gateway per NIC, stage layouts, 59.94/60 Hz | R3, R4, R5, R6, R7 | All outputs at the same time in the test set-up |
| 3.3 | Media: playback, loops, stills, animations, alpha, audio, hardware decode per vendor | R11, R12 | Media test with the pilot site's real files |
| 3.4 | Domain and storage: songs, playlists/services, themes, Bibles (Zefania and the delivery form of NBV21/HSV), CCLI registration and report | R2, R8, R13 | Import of the real library; CCLI report |
| 3.5 | Control UI (Avalonia): library, playlist, preview/take, live view, search, theme form, NL/EN | R1, R13 | Prepare and play a complete service |
| 3.6 | Server and remote: REST/WS with pairing token and roles, Companion subset, stage web view | R10 (partly) | Control from a tablet via the browser |
| 3.7 | Installer, signing, updates (Velopack); production package | — | Installation on the production PC |

### Phase 4 — Switchover

| # | What | Niels reviews |
|---|---|---|
| 4.1 | Shadow services with PfC next to the legacy system | Every shadow service |
| 4.2 | First real service with PfC; legacy system as fallback | Go per service |
| 4.3 | After a number of good services: legacy system off (**MVP**) | Decision |

### Later (after the MVP)

MAUI app for tablets and phones (R10), camera inputs and multiview (R5), DeckLink/SDI (R4),
4K production (R7), free slide, output profiles and stage editor, PowerPoint display (BP38), macOS/Linux parity
and macOS x64, HDR/10-bit, OMT, SongSelect API as soon as CCLI opens it up, other church locations.

## Way of working

- Documents and code in one public repository, `PresenterForChurch` (GPL-3.0-only; D10).
- Agents build per building block with tests and golden frames; Rust `unsafe` only in designated FFI crates,
  sanitizers and `cargo-deny` in CI (target architecture §8.5).
- Every step ends with something that runs on the test or production PC and that Niels reviews himself.
- No passwords, keys, CCLI numbers, song lyrics or personal data in the repos.
- Decisions in `decisions.md`; what was done per session in `logbook.md`.
