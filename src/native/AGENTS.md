<!-- SPDX-License-Identifier: GPL-3.0-only -->
# src/native — Rust engine workspace

Purpose: the native frame path (design `05-system.md`, specs B04, B05, B06). Today it holds spike S1:
a paced test pattern converted to UYVY/UYVA and published in the shared-memory ring.

| Crate | Purpose | `unsafe` |
|---|---|---|
| `crates/pfc-core` | Rational frame rates and grid, clocks, deadline pacer, CPU reference of RGBA → UYVY/UYVA | forbidden |
| `crates/pfc-shm` | Ring of `schema/shm/v1.md` (writer and a test reader) | **designated**; every block has a `SAFETY:` comment |
| `bins/pfc-engine` | Engine binary; subcommand `test-pattern` for S1 | forbidden |

Rules
- `unsafe` only in designated crates (`pfc-shm` now; later `pfc-abi`, `pfc-gpu-interop`, `pfc-ffmpeg-sys`).
- The NDI runtime never loads in the engine (boundary rule G-4); frames leave only through `pfc-shm`.
- A change to the ring layout or the colour/alpha convention changes `schema/shm/v1.md` first, then both
  implementations (`pfc-shm` and `src/dotnet/Pfc.Interop.Shm`), and the cross-language test.
- Pacing waits for absolute deadlines on the rational grid (`Pacer`); never "sleep for the rest of the tick".
- `pfc_core::color` is the golden reference for the GPU conversion shader; keep its tests exact.

Test: `cargo test`, `cargo clippy --all-targets -- -D warnings`, `cargo fmt --check` (in `src/native`).
