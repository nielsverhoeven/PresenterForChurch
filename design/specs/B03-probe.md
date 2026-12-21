# B03 — Pfc.Probe v0

| | |
|---|---|
| Phase | 0.3 |
| Requirements | R0 |
| Depends on | B01; V-PC-1 (production PC) |
| Design | `06-quality.md`; target architecture §1.4 |

## Goal
Measure what exists now (the legacy system) and later hold every PfC build to L1–L17.

## Scope
- In: NDI receiver that logs frame rate, drops, duplicate frames and jitter; cue id via NDI metadata (PfC) or
  an image marker (existing apps); PresentMon integration on Windows; report as Markdown + CSV.
- Out: photodiode hardware (separate), macOS/Linux measurements.
- Rule: measurements on the production PC are made only outside service times and announced to Niels in advance.

## Acceptance criteria
- [ ] AC1 Baseline measurement of the legacy system on the production PC, 1 hour, with report.
- [ ] AC1b The same baseline repeated on the production PC class before spike S1, so hardware effects are known (A1).
- [ ] AC2 The probe's own measurement error is determined and stated in the report.
- [ ] AC3 No third-party code with an incompatible licence in `Pfc.Probe`.

## Review by Niels
Read the measurement report.
