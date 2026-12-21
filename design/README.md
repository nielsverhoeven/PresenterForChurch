# Presenter for Church Design

*Version 0.1, 2026-12-21. Drafted with Niels (session 5). Status: draft, for review.*

This folder is the **governing design** for the build. Where `analysis/target-architecture.md` (v1.1) explains *why* the
technology was chosen, this folder says *what* the app does, *how* the operator uses it and *which building blocks*
come in which order, each with testable acceptance criteria. Agents build against a spec in `specs/`; Niels reviews
against the same criteria.

The application UI itself ships in English, Dutch, German and French; this design documentation is written in English.

The design lives in this public repository (`PresenterForChurch`), next to the code (D10).

## Order of precedence in case of conflict

1. A decision by Niels (`decisions.md`) or anything Niels says in the session.
2. This folder (`design/`).
3. `analysis/target-architecture.md` v1.1 (technical rationale, norms L1–L17).
4. `plan/plan-v0.3.md` (build order; updated where this design changes it, see §Changes vs plan v0.3).

## Contents

| File | Contents |
|---|---|
| [`01-product.md`](01-product.md) | Goal, users and roles, core workflows, what the MVP does and does not do |
| [`02-operator-ui.md`](02-operator-ui.md) | The operator's main screen: layout, panels, live behaviour, shortcuts, emergency buttons |
| [`03-outputs-and-ndi.md`](03-outputs-and-ndi.md) | Outputs, output profiles, NDI sources, NIC choice, discovery, alpha, failure behaviour (hard requirement) |
| [`04-remote-control.md`](04-remote-control.md) | Remote for iOS and Android: next/previous slide, API, pairing, MAUI app (hard requirement) |
| [`05-system.md`](05-system.md) | Compact system overview: processes, boundaries, repo layout, data model |
| [`06-quality.md`](06-quality.md) | Performance (R0), testing, golden frames, definition of done; place for the conclusions of the code analysis |
| [`07-ui-refresh.md`](07-ui-refresh.md) | Improvement plan for the operator interface: palette, menu structure, workspaces, work packages UX0–UX8 |
| [`specs/`](specs/README.md) | One spec per building block (B01…), with scope, interfaces and acceptance criteria |
| [`open-questions.md`](open-questions.md) | What Niels still has to decide or deliver |

## How an agent uses this folder

1. Read `README.md`, the file for the domain of the step, and the spec of the building block.
2. Build only what the spec says. Anything missing or contradictory: do not fill it in yourself but report it as an
   open question (`open-questions.md`).
3. A building block is done when all acceptance criteria are demonstrably met (test, measurement or demo) and the
   definition of done in `06-quality.md` has been followed.
4. A change to the design goes through a PR on this folder, with Niels as reviewer.

## Design decisions in this version

| # | Decision | Source |
|---|---|---|
| D1 | Form of the design: product and UX design plus build specs per building block | Niels, 2026-12-21 (decision card) |
| D2 | NDI output is a **hard MVP requirement** | Niels, 2026-12-21 |
| D3 | Remote control for **iOS and Android** (next/previous slide, like the legacy system's remote) is a **hard MVP requirement**; was "after the MVP" in plan v0.3 | Niels, 2026-12-21 ("macOS" in the first message was a typo for iOS) |
| D4 | Remote route: **one .NET MAUI app for iOS and Android**, no separate web remote | Niels, 2026-12-21 (decision card) |
| D5 | Main screen in the **usual slide-grid layout** (slide grid, click is live; preview optional) | Niels, 2026-12-21 (decision card) |
| D6 | Stream source: **one NDI source with alpha** (UYVA); fill+key remains an option per output | Niels, 2026-12-21 (decision card) |
| D7 | Remote app in the MVP: **browse plus service** (previous/next, live and next text, pick item, Blank and Logo, hardware buttons) | Niels, 2026-12-21 (decision card) |
| D8 | **No existing open-source package is a basis**: no fork, no bridge phase; PfC is an entirely new package (an earlier plan to start from an existing open-source package was dropped). The legacy system keeps running the services until PfC is stable | Niels, 2026-12-21 |
| D9 | Licence: **keep GPL-3.0-only** (with the additional permission for NDI linking, BP29), even though no code from other packages is used | Niels, 2026-12-21 |
| D10 | Repository: **one public repository `PresenterForChurch`** for documents and code; no separate `pfc` repo | Niels, 2026-12-21 |

## Changes vs plan v0.3

- **Phase 1 (first Sunday on a bridge package) is dropped** (D8). Phase 0.6 (test setup of the interim package) and the PR
  for the CCLI line (BP42) are dropped too. Phase 4 becomes: shadow services with PfC alongside the legacy system.
- All other places where plan v0.3 still refers to the bridge are superseded by D8:
  - 0.1: "NOTICE with the interim package's authors"
  - 0.2: "converter as oracle", "review in the bridge package"
  - 0.3: bridge package next to the legacy system
  - 3.1: "golden frames next to the bridge package"
  - 3.4: the interim package's song/Bible formats
  - 3.6: "stage webview via browser"
  - 4.x: "next to the bridge package"
- In `analysis/target-architecture.md`, the following are superseded as well: `Pfc.Node`, the interim package's song format as shared source (§6.2),
  the legacy import project name, and the interim host app's presentation source in §3.3.
- The interim package's song format is no longer a shared storage format; SQLite is leading from the start and the legacy import writes directly to
  the PfC library (B02).
- The stage webview is dropped from the MVP (the stage is an NDI/HDMI output).
- Companion wire compatibility with an existing package's API (target architecture §7) is dropped: PfC has its
  own endpoints.
- The GPL-3.0 obligation no longer comes from an existing package, but Niels keeps GPL-3.0-only by choice (D9).
- The remote control moves from "Later" to phase 3 (building block B10), see `04-remote-control.md`.
- Phase 3.6 ("Server and remote") is split into B09 (server API) and B10 (MAUI remote for iOS and Android).
- Every step of phase 3 now has a spec in `specs/`.
