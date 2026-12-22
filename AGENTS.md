<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Presenter for Church — guide for agents and contributors

Open-source presentation software for churches: operator app (Avalonia), engine (Rust), NDI gateway, remote-control
server and a remote app for Android and iOS. Everything in this repository is written in English. `CLAUDE.md` holds
the working agreements; this file says where things are.

| Where | What |
|---|---|
| `design/` | Product, operator UI, outputs and NDI, remote control, system, quality; `design/v0.1-scope.md` is the build contract of version 0.1 |
| `decisions.md`, `requirements.md`, `plan/` | Decisions, requirements, build plan |
| `schema/` | Contracts: `engine/v1` (protobuf), `shm/v1.md` (rings), `contracts/` (remote API, golden JSON) |
| `src/native/` | Rust workspace: `pfc-engine` and its crates — see `src/native/AGENTS.md` |
| `src/dotnet/` | .NET solution `Pfc.sln` — see `src/dotnet/AGENTS.md` and the `AGENTS.md` of every project |
| `src/mobile/` | Remote app (.NET MAUI), `Pfc.Mobile.sln` |
| `tools/` | `run-dev.sh` / `run-dev.ps1` (run from source), `ci/` (build, package, smoke test) |
| `docs/getting-started.md` | User guide for version 0.1 |
| `docs/central-server.md`, `deploy/central/` | The central library server: how to run it (Docker, Azure), settings, sign-in, sync |

Build and test:

    cd src/native && cargo build --release -p pfc-engine && cargo test --locked
    export AVALONIA_TELEMETRY_OPTOUT=1
    dotnet test src/dotnet/Pfc.sln -c Release      # PFC_ENGINE_BIN may name the engine; otherwise it is found in src/native/target

Run: `tools/run-dev.sh [--library <db>] [--demo]` (desktop app) or `dotnet run --project src/dotnet/Pfc.Host -- --demo` (headless).

Rules that apply everywhere: warnings are errors; SPDX header on every source file; no real lyrics, Bible text, personal
data, congregation names or other presentation products in the repository (`CLAUDE.md` rule 1 and 2); the UI thread and
the cue path do no I/O (G-5); live actions go only through `ShowController.Execute` (G-6); Rust `unsafe` only in FFI crates.
