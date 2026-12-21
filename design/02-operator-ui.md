# 02 — Operator UI: the operator's main screen

*Decision D5 (Niels, 2026-12-21): the usual slide-grid layout. A click on a slide puts it live immediately; a preview panel
with "Take" is a setting in the preferences.*

> Layout, colours and menu structure are being renewed: see [`07-ui-refresh.md`](07-ui-refresh.md), which wins on those points.

Technology: Avalonia 12 in `Pfc.Desktop`, MVVM (CommunityToolkit.Mvvm). The window only shows state; everything that
goes live runs via `Pfc.Show` to the engine (see `05-system.md`).

## Layout

```
┌──────────────────────────────────────────────────────────────────────────────────────┐
│ [Service ▾] [Search… Ctrl+F]     [Blank F1] [Logo F2] [Clear text F3] [Clear all F4] │
├──────────────┬─────────────────────────────────────────────────────┬─────────────────┤
│ SERVICE      │ SLIDE GRID of the selected item                     │ LIVE            │
│ 1 Welcome    │ ┌────────┐ ┌────────┐ ┌────────┐ ┌────────┐         │ ┌─────────────┐ │
│ 2 Ps 42 ●    │ │ V1     │ │ V1b    │ │ R      │ │ V2     │         │ │ Audience    │ │
│ 3 Reading    │ │ (live) │ │        │ │        │ │        │         │ └─────────────┘ │
│ 4 Song 123    │ └────────┘ └────────┘ └────────┘ └────────┘         │ ┌─────────────┐ │
│ 5 Announce.  │ ┌────────┐ ┌────────┐                               │ │ Stream      │ │
│              │ │ R      │ │ End    │   Arrangement: V1 R V2 R End  │ └─────────────┘ │
│ ──────────── │ └────────┘ └────────┘                               │ ┌─────────────┐ │
│ LIBRARY      │                                                     │ │ Stage       │ │
│ Songs        │                                                     │ └─────────────┘ │
│ Bible        │                                                     │ Next: V2        │
│ Media        │                                                     │ Clock 10:14     │
├──────────────┴─────────────────────────────────────────────────────┴─────────────────┤
│ Audience ● Stream ● Stage ●   NDI: 3 sources, 5 rcv   Remote: 2 connected   CCLI ●   │
└──────────────────────────────────────────────────────────────────────────────────────┘
```

| Panel | Contents | Behaviour |
|---|---|---|
| Service (top left) | Items of the open service, number, title, type icon; the live item has a red dot | Drag to reorder; `Enter` opens the item in the grid without putting anything live |
| Library (bottom left) | Tabs Songs, Bible, Media, Presentations | Search with FTS (≤ 50 ms); double-click adds to the service |
| Slide grid (centre) | All slides of the selected item as thumbnails, with section label (V1, R, B) | Click = live. Live slide outlined in red, next slide dotted. Sizes S/M/L |
| Live (right) | Small view per output (from the preview ring, ≤ 10 fps), next slide, clock, timer | Click on an output shows it large; read-only |
| Status bar | State per output, NDI sources and number of receivers, connected remotes, CCLI | Orange or red with a short text when something goes wrong; click opens the details |

On a narrow window (the preparer's laptop) the Live panel collapses into a bar above the grid.

## Live behaviour

- **Direct live** is the default: a click or key puts the slide live in the same tick (L1). There is no confirmation.
- **Preview mode** (preference): a fourth column "Preview" appears; a click puts the slide in preview, `Ctrl+Enter` or
  *Take* puts it live. Remote actions always go straight live, also in preview mode.
- Changing the service or the arrangement never changes what is live; the live slide stays until the operator or a
  remote pages on.
- After the last slide of an item, *next* goes to the first slide of the next item (proposal, V-UI-1; configurable:
  stop).
- A reading is automatically split over slides (verse boundaries, maximum lines per theme).

## Shortcuts

| Key | Action |
|---|---|
| `→` / `Space` / `PageDown` | Next slide |
| `←` / `PageUp` | Previous slide |
| `↓` / `↑` | Next / previous item (without putting live) |
| `1`–`9` | Jump to section (V1…V9); `R` chorus (refrein), `B` bridge |
| `F1` | Blank (black on all audience outputs) |
| `F2` | Logo |
| `F3` | Clear text layer (background stays) |
| `F4` | Clear all |
| `Ctrl+F` | Search the library |
| `Ctrl+L` | Enter a lower third (name, role) |
| `Ctrl+M` | Type and show a stage message |
| `Ctrl+Enter` | *Take* (preview mode only) |

Live shortcuts do not work while a text field has focus; `F1`–`F4` always work.

A Bluetooth presenter (clicker) sends `PageUp`/`PageDown` and therefore works without extra code.

## Other screens

| Screen | MVP contents |
|---|---|
| Edit song | Title, authors, copyright, CCLI number, songbook and number, sections with label, arrangements |
| Themes | Form (no free-form editor): font, size, colour, shadow, position, background |
| Outputs | See `03-outputs-and-ndi.md` |
| Remote devices | Show pairing code/QR, list of paired devices with role, revoke |
| Settings | Language EN/NL/DE/FR, preview mode, CCLI licence (local), import |

## Quality requirements for the UI

- UI response p95 ≤ 50 ms (L14); a live action costs p99 ≤ 5 ms on the UI thread (step A, L17).
- No modal dialog while live, except on exit.
- All texts via `.resx` (EN, NL, DE and FR), church terms from a fixed glossary.
- Fully operable by keyboard; contrast per WCAG AA in the dark theme (default: dark, so as not to light up the
  auditorium).
