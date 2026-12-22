# 05 — System overview

*Summary of `analysis/target-architecture.md` v1.1 (§2, §6, §8.1). In case of doubt this overview governs the boundaries
and the target architecture governs the details and norms.*

## Processes

```
                   ┌───────────────────────────── production PC (Windows) ─────────────────────────────┐
 iOS/Android       │  Pfc.App (C#, .NET 10)                         pfc-engine (Rust, separate process)│
 Pfc.Remote ──WSS──┼─► Pfc.Server ─► Pfc.Show ─► Pfc.Engine.Client ═pipe/protobuf═► clock, scene, layer│
 Companion ──HTTPS─┼─►     ▲            ▲                                          wgpu compositor     │
                   │  Pfc.Desktop (Avalonia)    Domain + storage (SQLite)          text, FFmpeg decode │
                   │       ▲ preview ring (shm) ◄──────────────────────────────────  screen windows ──► HDMI
                   │                                                               readback ring (shm) │
                   │  Pfc.NdiGateway (C# NativeAOT), one per NIC ◄───── UYVY/UYVA slots ──┘            │
                   │       └──► NDI sources on the AV network                                          │
                   │  pfc-launcher + pfc-guard: start, supervise, hold the last image                  │
                   │  Pfc.MediaProbe: separate helper process that analyses new media files            │
                   └───────────────────────────────────────────────────────────────────────────────────┘
```

## Boundary rules

| # | Rule |
|---|---|
| G-1 | No frame, texture or per-frame callback across the C# ↔ Rust boundary. C# sends *scenes* (what is on each layer), the engine makes pixels |
| G-2 | The C ABI stays small (± 10 functions); all messages are protobuf in `schema/engine/v1`, versioned |
| G-3 | Frames between processes go only via shared memory per `schema/shm/v1.md` |
| G-4 | The NDI runtime loads only in `Pfc.NdiGateway` and `Pfc.Probe` |
| G-5 | The UI thread and the cue path do no I/O and never wait for the server, storage or the network |
| G-6 | Everything a remote can do runs through the same commands in `Pfc.Show` as the operator UI; there is one source of truth for what is live |
| G-7 | `Pfc.Contracts` (DTOs server ↔ remote) has no dependency on UI or engine and is shared by both sides |

## Layer model (bottom to top)

This is the only layer list; other files refer to it. Equal to target architecture §3.3.

| # | Layer | Contents | MVP |
|---|---|---|---|
| 0 | Background colour | solid colour or black (*Blank*) | yes |
| 1 | Video input | camera or NDI source | after the MVP |
| 2 | Media | background video, still, loop | yes |
| 3 | Slide | song text, Bible text, presentation page, with copyright/CCLI line per theme | yes |
| 4 | Lower third | name and role | yes |
| 5 | Announcement | image or PDF page | yes |
| 6 | Overlay | logo (*Logo*), clock | basic |
| 7 | Message | short notice over everything | yes |
| 8 | Mask | crop per output | after the MVP |

Every layer has one active cue and its own *Clear*. An *output profile* determines per output which layers are visible; the
definitions of the output profiles Audience, Stream and Stage are in `03-outputs-and-ndi.md`. The idea comes from established commercial
presentation software; no code is taken over (D8).

## Data model (core)

```
Library ─┬─ Song (title, authors, copyright, CCLI no., songbook+number, sections, arrangements)
         ├─ Bible (translation, language, licence, books/chapters/verses)
         ├─ Presentation (slides: text blocks, image/PDF page, notes)
         └─ MediaItem (file, type, loop, hw-decode, audio)
Playlist (service) ── PlaylistItem → Song+arrangement | Bible passage | Presentation | MediaItem | LowerThird | Message
Theme (kind: general, song, Bible, presentation; blocks) ── Output profile (layer set) ── Output (screen or NDI: resolution, fps, format, NIC group)
StageLayout · RemoteDevice (name, role, token hash, last seen) · UsageLog (CCLI)
```

## Repo layout (code part of this repository, still to be created)

```
PresenterForChurch/   (documents: analysis/ design/ plan/ ...; code as below)
  schema/engine/v1/*.proto  schema/shm/v1.md  schema/contracts/golden/*.json  shaders/
  src/native/   (Cargo) pfc-abi pfc-core pfc-gpu pfc-gpu-interop pfc-text pfc-media pfc-ffmpeg-sys pfc-audio
                pfc-out-display pfc-shm pfc-ipc · bins/pfc-engine pfc-launcher
  src/dotnet/   (Pfc.sln) Pfc.Domain Pfc.Storage Pfc.Import Pfc.Show Pfc.Engine.Client Pfc.Contracts
                Pfc.Desktop Pfc.Server Pfc.NdiGateway Pfc.Interop.Ndi Pfc.Interop.Shm Pfc.Probe Pfc.MediaProbe
  src/mobile/   (Pfc.Mobile.sln, own solution: iOS builds only on macOS) Pfc.Remote (MAUI: iOS, Android)
  third_party/native.toml
  tests/golden-frames/  scenario/  tools/
  LICENSES/ NOTICE REUSE.toml deny.toml rust-toolchain.toml global.json
```

Every module gets a short `AGENTS.md` (purpose, boundaries, how to test, what is not allowed); this steers agents
better than one large document. The design and the code live in the same public repository (D10); module
`AGENTS.md` files link to the design.

## Technology choices (fixed until a measurement shows otherwise)

| Component | Choice |
|---|---|
| Application, UI, server | .NET 10 LTS, C#, Avalonia 12, ASP.NET Core (Kestrel, Minimal APIs, WebSockets) |
| Render core | Rust, wgpu (D3D12/Metal/Vulkan), FFmpeg with hardware decode |
| NDI | `Pfc.NdiGateway` in C# NativeAOT, NDI 6 SDK, runtime loaded dynamically |
| Storage | SQLite (WAL); media as files in a managed folder; export to open formats (OpenLyrics) |
| Remote app | .NET MAUI (iOS, Android), CommunityToolkit.Mvvm |
| Installer and updates | Velopack |

The code analysis (separate analysis) may make recommendations here; they go into `06-quality.md` and, if they change a
choice, as a decision point for Niels.
