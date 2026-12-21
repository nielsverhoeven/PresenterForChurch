# B02 — legacy import

| | |
|---|---|
| Phase | 0.2 |
| Requirements | R13, R2 |
| Depends on | B01; an encrypted copy of the real legacy `Data` folder (outside any repo) |
| Design | `01-product.md` |

## Goal
All songs from the legacy system enter the PfC library without loss (SQLite, schema from B07; until B07 is ready, an
intermediate JSON format that B07 reads).

## Scope
- In: `Pfc.Import` (CLI and library): read the legacy song database (a song table and a lyrics table with RTF);
  RTF to plain text with line breaks; recognise section labels (including Dutch: Couplet, Refrein, Brug, Slot);
  CCLI number from the CCLI number field; authors and copyright; a report of everything not recognised.
- Also in (added 2026-12-21): legacy schedules as services, with their pictures (see `Pfc.Import/AGENTS.md`).
- Out: video items, legacy themes and Bibles, schedules in the old format.
- Data handling: the intermediate JSON and the HTML comparison view contain real lyrics, so they live only outside
  any repo and encrypted.

## Acceptance criteria
- [ ] AC1 100% of songs imported or listed in the report with a reason.
- [ ] AC2 Sample of 50 songs: text and sections identical to the legacy system (checked by Niels).
- [ ] AC3 Tests run on synthetic fixtures; no real lyrics in the repo.
- [ ] AC4 Export to OpenLyrics XML for checking and exchange.

## Review by Niels
Compare imported songs side by side with the legacy system (first via a simple HTML view, later in the operator UI); read the
import report.
