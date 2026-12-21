# B08 — Operator UI (Avalonia)

| | |
|---|---|
| Phase | 3.5 |
| Requirements | R1, R13 |
| Depends on | B04, B07 |
| Design | `02-operator-ui.md` |

## Goal
The operator can prepare and run a complete service with `Pfc.Desktop` in the usual slide-grid layout.

## Scope
- In: main screen (service, library, slide grid, live panel, status bar); shortcuts and clicker; preview mode as a
  preference (Take = Ctrl+Enter); stage message input field (Ctrl+M); song and theme forms; Outputs screen (from
  B05); Remote devices screen (from B09); EN, NL, DE and FR.
- Out: free-form editors, multiview.

## Acceptance criteria
- [ ] AC1 Workflows W1 and W2 from `01-product.md` can be performed in full with the keyboard alone.
- [ ] AC2 L14 (p95 ≤ 50 ms) and L17 (step A p99 ≤ 5 ms, GC p99 ≤ 2 ms) in a 4-hour soak with 10,000 songs.
- [ ] AC3 Editing the service or an arrangement never changes what is live (scenario test).
- [ ] AC4 All strings come from `.resx`; no hard-coded text in any language.
- [ ] AC5 The stage message can be sent with Ctrl+M and cleared.

## Review by Niels
Prepare and play a complete service; let a volunteer from the team try it.
