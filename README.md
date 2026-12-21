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

Note: some documents written before 21-12-2026 assume an earlier plan to start from an existing open-source
package. That plan was dropped (see `decisions.md`, 21-12-2026); those documents are kept as they were
written, as a record.

Working agreements:

- No passwords, licence keys, CCLI numbers, song lyrics or personal data in this repository.
- Working model: Niels decides what needs to happen, Claude builds it with agents, Niels reviews the result.
  Plans describe *what* and *in which order*, not hours, money or calendar.
