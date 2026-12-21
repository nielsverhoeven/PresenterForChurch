# Presenter for Church

Open-source presentation software for churches, with NDI output and a mobile remote control app for iOS and
Android. Presenter for Church (PfC) is a **new software package, built from scratch**. The application is
written in .NET/C#, with a native hot path (Rust/C++) where efficiency and low latency demand it
(requirement R0).

This is a public repository (`PresenterForChurch`) that holds both the documents (requirements, analyses,
decisions, design and plan) and, later, the code (GPL-3.0-only). Earlier research is archived privately.
Everything in this repository is in English.

| Folder / file | Contents |
|---|---|
| `requirements.md` | Requirements R0–R13 that everything is tested against |
| `decisions.md` | Decisions by Niels per session |
| `analysis/` | The target architecture (`target-architecture.md`) and the development environment (still open) |
| `design/` | Product and UX design and build specs per building block |
| `plan/` | The build plan; `plan-v0.3.md` is current (build order) |
| `logbook.md` | What was done per session |
| `CLAUDE.md` | Project instructions for Claude: working model, where things are, rules, status |
| `START-HERE.md` | Setting the project up on another device |
| `docs/getting-started.md` | User guide for version 0.1: install, import, service, outputs, pairing a phone |
| `src/` | The code: `native/` (engine, Rust), `dotnet/` (app, server, gateway), `mobile/` (remote app) |

Note: some documents written before 21-12-2026 assume an earlier plan to start from an existing open-source
package. That plan was dropped (see `decisions.md`, 21-12-2026); those documents are kept as they were
written, as a record.

## Status: version 0.1

Version 0.1 is a working application: the operator runs a service (songs, Bible passages, text slides) from a slide
grid; the picture goes to a screen and over the network as NDI sources (Audience, Stream with alpha, Stage); a phone
(Android, iOS) pairs with a code and pages through the slides. The desktop app (`pfc-desktop`), the headless host
(`pfc-host`), the engine and the NDI gateway are built and tested end to end in CI. What is not in 0.1 (video, audio,
GPU compositing, installer) is listed in `design/v0.1-scope.md`. See [`docs/getting-started.md`](docs/getting-started.md)
to install and run it; `tools/run-dev.sh` / `tools/run-dev.ps1` run it from source. The NDI runtime is not shipped.

Working agreements:

- No passwords, licence keys, CCLI numbers, song lyrics or personal data in this repository.
- Working model: Niels decides what needs to happen, Claude builds it with agents, Niels reviews the result.
  Plans describe *what* and *in which order*, not hours, money or calendar.
