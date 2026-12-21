# 06 — Quality, performance and definition of done

## Performance (R0 is leading)

The norms L1–L17 from `analysis/target-architecture.md` §1.2 apply in full. The most important ones for the operator:

| What the operator notices | Norm |
|---|---|
| Click → image on the audience screen | L1: p99 ≤ 40 ms at 60p |
| Click → frame at the NDI decoder | L4: p99 ≤ 4 frames |
| Tap on the phone → image | remote transport p95 ≤ 30 ms, then L1 (see `04-remote-control.md`) |
| No stutters | L11: 0 unintended drops or duplicate frames in 4 hours |
| Engine crash | L15: image back ≤ 2 s, last image stays up |
| Controls respond | L14: p95 ≤ 50 ms |

Every norm is measured with `Pfc.Probe`. Performance gates in CI require a fixed test PC as self-hosted runner
(never the production PC, rule 5; V-PERF-1); until one exists, performance ACs are manual measurements. Measurements
on the production PC happen only outside service hours and after announcing them to Niels.

## Definition of done (per building block)

1. All acceptance criteria in the spec are demonstrably met (test, measurement report or short recording).
2. Unit and integration tests green on Windows and Linux; macOS nightly.
3. Performance norms named by the spec are measured and included in the report.
4. No new warnings from analyzers, `clippy`, `cargo-deny`; `unsafe` only in designated FFI crates.
5. SPDX headers and `REUSE.toml` are correct (`reuse lint` green).
6. No sensitive data (rule 1 of `CLAUDE.md`): scan before the push.
7. `AGENTS.md` of the affected modules updated.
8. Adversarial review by a separate agent (opus) before it goes to Niels.
9. Niels has reviewed the result in person, in the way the spec describes.

## Test types

| Type | Where | Example |
|---|---|---|
| Unit | Every project | Arrangement → slides; verse split of a reading |
| Contract | `schema/contracts/golden` | WS snapshot and events ↔ `Pfc.Remote` |
| Golden frames | `tests/golden-frames` | Song with theme, lower third with alpha, stage layout; per-pixel comparison with tolerance |
| Performance | `Pfc.Probe` | cue→flip, cue→NDI, drops over 4 hours (soak) |
| Scenario | `scenario/` | Play a complete service with a script, including remote commands and an engine crash |
| Manual | Test setup | By Niels, following the review steps in the spec |

## Recommendations from the code analysis

*To be filled in.* The thread analysing the source code for quality, buildability and performance delivers its
conclusions here; every recommendation that changes a design choice (for example a component in another language)
becomes a decision point in `open-questions.md`.
