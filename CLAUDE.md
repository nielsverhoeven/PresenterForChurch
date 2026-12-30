# Presenter for Church — project instructions for Claude

This is the repository of **Presenter for Church (PfC)**: open-source presentation software for churches,
built from scratch, with NDI output and a remote app for iOS and Android. This repository holds the
requirements, decisions, design, plan and logbook, and the code will be built here as well (GPL-3.0-only).
**Everything in this repository is written in English**, including commit messages.

Device-specific setup (local paths, work folders, knowledge vault, sync scripts) lives in an untracked
`CLAUDE.local.md` next to this file; read it when it exists.

At the start of every session, read in this order: `START-HERE.md` (only on a new device), `README.md`,
`decisions.md`, `plan/plan-v0.3.md`, the last section of `logbook.md`. The technology is described in
`analysis/target-architecture.md` (v1.1) and the product design in `design/`; read the sections that
today's step touches.

## Working model

Niels decides what needs to happen, Claude builds it with agents, Niels reviews the result.
Plans describe *what* and *in which order*, with what Niels reviews per step. No hours, euros,
calendars, P90 estimates, stop rules or capacity questions. Do present technical decision points
(architecture, licence, scope of a delivery): briefly, with advice. When in doubt: build and have it reviewed.

## Where things are

| File or folder | Contents |
|---|---|
| `requirements.md` | Requirements R0–R13; R0 (efficiency and low latency) is leading |
| `decisions.md` | Decisions by Niels per session, with decision point codes BP1–BP44 and D1–D9 |
| `design/` | Product, operator UI, outputs and NDI, remote control, system, quality, build specs B01–B11 |
| `analysis/` | **`target-architecture.md` v1.1**, `development-environment.md` |
| `plan/` | **`plan-v0.3.md` is current** (build order in phases) |
| `logbook.md` | What was done per session |
| `START-HERE.md` | Setting the project up on another device |
| `src/`, `schema/`, `tests/`, `tools/`, `docs/` | The code (engine, .NET apps, remote app), contracts, golden frames, scripts, user guide |
| `docs/central-server.md`, `deploy/central/` | The central library server (PfC Central): running it, settings, sign-in, sync |
| `docs/api.md`, `docs/mcp-server.md` | The library API of PfC Central and the MCP server for AI assistants |
| `docs/ai-tools.md` | Claude and other AI tools that operate the desktop application (MCP) |
| `docs/winget.md`, `installer/winget/` | The WinGet package: manifest, first submission, automatic updates |
| `CONTRIBUTING.md` | Pull request rules, commit convention, versions and releases, build layout for CI |

Earlier research and analyses are archived privately and are not part of this repository.

## Status (updated 22-12-2026)

Target architecture v1.1, plan v0.3 and design v0.1 are done, and **version 0.1 of the application is built**
(`design/v0.1-scope.md` says what it contains and where it simplifies the design; `docs/getting-started.md` says
how to run it). Code: Rust engine in `src/native`, .NET projects in `src/dotnet` (`Pfc.sln`), the MAUI remote app
in `src/mobile`; every module has an `AGENTS.md`. The Android remote app has run on an emulator (pairing, paging; a
start-up crash was fixed there), not yet on a real phone. Next: Niels tests v0.1 on the Windows PC and on his phones
(audience screen on a second monitor, pairing, legacy import on the real library; NDI with a real receiver on the
same PC is verified, see the logbook), then the items left out
of v0.1: media (B06), `Pfc.Probe` (B03), the installer (B11), per-NIC NDI groups and the measured norms. A central library server (`Pfc.Central`, design `08-central-server.md`) with a sync to the application was
added in session 20; it is built and tested but not yet used with the real library. The operator interface was
renewed in session 21 (`design/07-ui-refresh.md`: menu bar, tool bar, three workspaces Show, Edit and Bible, one settings
window); the logbook lists the open points and the choices that wait for Niels' review. Niels
supplies: an encrypted copy of the legacy system's data folder (outside every repo), the choice of the
production PC (GPU, Windows build), the inventory of current usage with the team and the licence applications
(Bible translations, CCLI). Whether development happens on a home server is still open in
`analysis/development-environment.md`.

## Rules

1. **Never in this repo:** passwords, keys, tokens, CCLI numbers, song lyrics, Bible texts under licence,
   personal data, copies of the legacy database, the name of the congregation or of other presentation
   software products. The legacy data copy is kept encrypted outside every repo and outside cloud sync.
2. **Other software:** other presentation products may only be studied from public sources and their own
   files, outside this repo; no decompilation, no copying. Findings are recorded privately, not here.
3. **Licence:** code GPL-3.0-only with SPDX headers and `REUSE.toml`; the gateway, probe and NDI interop
   paths get the additional permission (§7). PfC contains no code from other presentation packages. Rust
   `unsafe` only in designated FFI crates.
4. **Production equipment:** the production PC is never a CI runner; touch nothing during a service;
   announce interactive sign-ins and hardware actions first so that Niels can do them.
5. **Recording:** every decision by Niels in `decisions.md`; every session a section in `logbook.md`.
   Further recording outside this repo is described in `CLAUDE.local.md`.
6. **Multiple devices:** Niels works alternately on several laptops. Start with `git pull`, end every
   session with a commit and push. What a next session needs to know belongs in this repo (or, if it
   names the congregation or other products, in the private notes), not only in Claude's memory.

## Working with agents

- Large pieces of work (research, analyses, building blocks, reviews) go through parallel agents or a
  workflow; the main session orchestrates and writes the synthesis. Always pass the model explicitly, in
  every `agent()` call and in `meta.phases`: build, writing and search agents `sonnet`, review,
  verification and jury agents `opus`. After a model change, start a new run, do not resume with
  `resumeFromRunId`.
- Every delivery is verified before it goes to Niels: adversarial review, and for documents a scan for
  sensitive data and names (rule 1) before the push.
- Stop at about 80 % of the session's token budget: finish the current step, record the status (commit and
  push, logbook), and then ask Niels via `AskUserQuestion` whether you may continue. Ask other open
  questions via `AskUserQuestion` too, so that he can answer from his phone.
- Commit messages in English, descriptive; small commits per completed step.
- Pull request titles follow Conventional Commits (`feat(engine): ...`, `docs: ...`; see `CONTRIBUTING.md`).
  Pull requests are squash-merged, so the title becomes the commit on `main` and sets the version. `main` is
  protected by a ruleset: no direct pushes, and the checks `ci-gate` and `pr-title` must pass.
