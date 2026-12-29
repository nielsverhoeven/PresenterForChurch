<!-- SPDX-License-Identifier: GPL-3.0-only -->
# src/native — Rust engine workspace

Purpose: the native frame path (design `05-system.md`, specs B04, B05, B06). `pfc-engine run` is a separate
process that receives **declarative scenes** from the C# application (`schema/engine/v1/engine.proto`, length-prefixed
protobuf over stdin/stdout) and turns them into pixels on screen windows, NDI rings (shared memory for
`Pfc.NdiGateway`) and a small preview ring. It keeps no show state: after a restart the client sends `Configure` and the
last `SetScene` again. Scope and deviations of v0.1 (CPU compositor D-1, stdio transport D-3): `design/v0.1-scope.md`.

| Crate | Purpose | `unsafe` |
|---|---|---|
| `crates/pfc-core` | Rational frame rates and grid, clocks, deadline pacer, CPU reference of RGBA → UYVY/UYVA | forbidden |
| `crates/pfc-shm` | Ring of `schema/shm/v1.md` (writer and a test reader); formats UYVY, UYVA, BGRA (preview) | **designated**; every block has a `SAFETY:` comment |
| `crates/pfc-ipc` | `engine/v1` messages (prost, compiled by `protox` in `build.rs`, no system `protoc`), proto3 JSON mapping (pbjson), framing | forbidden |
| `crates/pfc-render` | `Compositor` trait and `CpuCompositor` (`tiny-skia` pixels, `cosmic-text` layout, `image` PNG/JPEG): layers, output profiles, text raster cache, fades, stage layouts; bundled font Inter (OFL) | forbidden |
| `crates/pfc-out` | Sinks: `ring` (worker thread per NDI/preview ring, paced on the rational grid, conversion cached per composite), `display` (winit + softbuffer windows) | forbidden |
| `bins/pfc-engine` | Binary. `run` (protocol endpoint), `render` (scene JSON → PNG), `test-pattern` (spike S1) | forbidden |

## Threads of `pfc-engine run`
- **Main thread**: the winit event loop (required on macOS/Windows). Without a display server it is skipped and every
  screen output reports `OutputStatus FAILED`; ring outputs keep working.
- **stdin reader** → **controller** (owns the output set, writes all replies to stdout) → one **worker per ring**.
- stdout carries *only* protocol frames. Logs go to stderr (`eprintln!`). Never `println!` in the engine.

## Latency and caches
- A ring worker waits for its grid deadline with `recv_timeout`, so a `SetScene` is **composed on arrival** and the
  newest composite is ready for the very next grid tick; frames are still published only on the grid (the last 2 ms
  before a deadline belong to the pacer).
- `Prewarm` goes to `pfc-render::Prewarmer` (one thread, newest request wins). It rasterises with its **own** font system
  (`Resources::prewarm_resources`) and takes the shared raster cache lock only for a lookup and an insert, never while
  rasterising, so a live `SetScene` is never delayed. The cache is LRU-bounded (96 entries, 160 MB).
- **Images** (`pfc-render::ImageCache`, shared by the live and the prewarm resources): decoded once per path (key path +
  mtime + size, metadata re-checked at most once a second), decoded outside the cache lock (a per-key once-cell, so two
  threads never decode the same file), scaled copies per target size derived from the source, byte-bounded (384 MiB,
  scaled copies evicted first). Prewarm covers background, announcement and logo images. A missing or corrupt file is
  "no image" with one `Error` event, never a panic or a stall.
- `Resources::new_deferred` + a warm-up thread run at start-up: `Ready` is sent **first**, system fonts are scanned and
  added in the background afterwards (a first scene before that uses the bundled Inter).
- **Idle rings:** a ring worker keeps composing, but while an NDI ring has a gateway heartbeat and zero receivers it
  converts, copies and publishes nothing; a slot that already holds the current composite generation is published
  without a payload copy (`schema/shm/v1.md`, "Slot reuse and idle"). The NDI deadline wait spins only the last 0.5 ms
  (the preview ring none): the grid position comes from the deadline, not from the wake-up time.
- **Monitors:** `Monitors` is sent after `Ready`, on `ListMonitors`, and by itself when the list changes (checked every
  0.5 s with a window open, every second without). A stored rectangle is the choice of monitor; a stored name
  (`Display.monitor_name`) must agree with it and every monitor of the stored set (`Display.monitor_layout`, the
  rectangles of all monitors at the moment of choosing) must still be connected. The set is what holds on Windows, where
  the name is that of an output slot (`\\.\DISPLAY1`) that the remaining screen can take over. The index counts only
  without a rectangle (`pick_monitor`). There is
  **never a fallback** to another monitor (`OutputStatus FAILED "monitor N not present"`; retried every 2 s, also after a
  window that could not be created). A monitor shows **one output**: a second window for it is refused (`MONITOR_TAKEN`, retried the same
  way), whichever output has it keeps it; windowed debug windows are exempt (`occupant`). An open window whose monitor goes away is closed within 500 ms, reported as failed
  and reopened when the monitor is back (`may_stay_open`). A window found on another monitor than its own (by the place
  of its centre; its own monitor is tested first because rectangles can overlap) is closed too, but only after it has
  been open for 2 s and was seen there twice in a row: a window system may report a wrong place while it is placing a
  window. Such an output is parked (`MISPLACED`) and not opened again until the monitors change or a new `Configure`
  arrives. Listing monitors and opening a window are guarded against a panic of the
  windowing library during a hot-plug. On the primary monitor the window shows the cursor and Esc/Alt+F4 stops it (`Stopped`, message
  `window closed`); elsewhere it is cursor-less and not closable.
- **Logo screen** (`Overlay.logo`): Audience = background colour (no background image) + logo contained in the frame with a
  10 % margin, no slide/lower third/announcement (message stays); Stream = fully transparent; Stage unaffected.
- Version: `PFC_VERSION` at build time, else the Cargo package version (`Ready.engine_version`, `--version`).

## Rules
- `unsafe` only in designated crates (`pfc-shm` now; later `pfc-abi`, `pfc-gpu-interop`, `pfc-ffmpeg-sys`).
- The NDI runtime never loads in the engine (boundary rule G-4); frames leave only through `pfc-shm`.
- A change to `engine.proto` is additive (new field numbers); a breaking change is a new `schema/engine/v2`. The C#
  client (`Pfc.Engine.Client`) is generated from the same file.
- A change to the ring layout or the colour/alpha convention changes `schema/shm/v1.md` first, then both
  implementations (`pfc-shm` and `src/dotnet/Pfc.Interop.Shm`), and the cross-language test.
- Pacing waits for absolute deadlines on the rational grid (`Pacer`); never "sleep for the rest of the tick".
- The compositor renders only when the scene changes, while a fade runs, or when the stage clock reaches a new second.
  A ring worker converts to UYVY/UYVA only when the composite changed, but publishes every grid frame.
- `pfc_core::color` is the golden reference for the GPU conversion shader; keep its tests exact.
- Test fixtures use invented placeholder text only. No real lyrics, Bible text or names of sites/products.
- Fonts: the bundled Inter is the fallback and the only font golden frames use. Another bundled font needs an open
  licence, a file in `LICENSES/` and a `.license` sidecar.

## Test
In `src/native`: `cargo test`, `cargo clippy --all-targets -- -D warnings`, `cargo fmt --check`.
- `pfc-render/tests/golden.rs` compares `tests/golden-frames/*.scene.json` with the PNGs next to them
  (640x360, tolerance per pixel). After an intended visual change: `PFC_UPDATE_GOLDEN=1 cargo test -p pfc-render --test golden`
  and look at the images.
- `bins/pfc-engine/tests/engine_process.rs` starts the real `pfc-engine run` and speaks the protocol (rings, fade,
  ping, EOF, failed outputs, no display).
- Timing at 1080p: `cargo run --release -p pfc-out --example timing`.
- By hand: `pfc-engine render --scene s.json --profile stream --size 1920x1080 --out frame.png`.
- A real window needs a desktop session: `pfc-engine run` with a `Display { windowed_debug: true }` output.
