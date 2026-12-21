# B01 — Foundation: code layout, CI and licence

| | |
|---|---|
| Phase | 0.1 |
| Requirements | — (prerequisite for everything) |
| Depends on | Niels' approval of the code layout inside this repository (D10) |
| Design | `05-system.md` |

## Goal
An empty but complete code layout in this repository in which agents can build safely: both toolchains, CI on three operating systems,
licence per path, and a pointer to the design.

## Scope
- Build discipline (A5): an agent note per module, layer checks in CI, render and soak benchmark harnesses with
  budgets, and a fake for every native seam (engine, gateway, NDI runtime).
- In: repo layout from `05-system.md`; Cargo workspace and `Pfc.sln` with empty projects that build; a separate
  `Pfc.Mobile.sln` for the MAUI app (B10), because iOS only builds on macOS; CI (Windows, Linux per push; macOS
  nightly); the mobile build runs in a macOS job or the existing iOS pipeline; `REUSE.toml` with the licence per
  path: GPL-3.0-only (D9), with additional permission for gateway, probe and NDI interop
  (BP29); `NOTICE`; `deny.toml`; root `AGENTS.md` (and one per module) that links to the design in
  this repository (`design/`); a secrets and PII scan in CI.
- Out: functional code.

## Acceptance criteria
- [ ] AC1 `dotnet build` (`Pfc.sln`) and `cargo build` succeed on Windows, Linux and macOS in CI; `Pfc.Mobile.sln`
      builds in the macOS job or the existing iOS pipeline.
- [ ] AC2 `reuse lint` and `cargo deny check` are green.
- [ ] AC3 A commit with a fake key or a song-lyric fixture without clearance is rejected by CI; the secrets and PII
      scan is green on the repo.
- [ ] AC4 The production PC is not a CI runner.

## Review by Niels
See green CI; read `REUSE.toml` and `NOTICE`.
