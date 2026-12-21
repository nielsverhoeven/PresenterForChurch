# B07 — Domain and storage

| | |
|---|---|
| Phase | 3.4 |
| Requirements | R2, R8, R13 |
| Depends on | B01, B02, B04 (`engine/v1` schema) |
| Design | `01-product.md`, `05-system.md` |

## Goal
Songs, services, Bibles, themes and CCLI registration in a fast, reliable library.

## Scope
- In: `Pfc.Domain`, `Pfc.Storage` (SQLite WAL, migrations); FTS5 search with diacritic folding and song numbers
  (`Ps 42`, `Song 123`); arrangements per service item; service templates; Bibles (Zefania XML and the delivery
  format of NBV21/HSV), reading → slides; themes; CCLI log and CSV report per period; autosave and undo/redo;
  `Pfc.Show` (state → scenes, commands such as `slide.next` for both the operator UI and remote).
- Out: free-form slide editor, SongSelect API.

## Acceptance criteria
- [ ] AC1 Search ≤ 50 ms on 10,000 songs.
- [ ] AC2 The real library (from B02) loads without errors.
- [ ] AC3 `Pfc.Show` has a single command entry point shared by the operator UI and the server (G-6), with unit tests per command.
- [ ] AC4 `Pfc.Show` command set is complete and tested; preview/take works; what is live never changes on edit.
- [ ] AC5 CCLI report over a test period matches the services played.
- [ ] AC6 The copyright/CCLI line is visible per theme.

## Review by Niels
Assemble a service with real songs and readings; read the CCLI report.
