# 02 — Operator UI: the operator's main screen

*Decision D5 (Niels, 2026-12-21): the usual slide-grid layout. A click on a slide puts it live immediately; a preview panel
with "Take" is a setting in the preferences.*

> Colours, design tokens and the menu table are in [`07-ui-refresh.md`](07-ui-refresh.md).

Technology: Avalonia 12 in `Pfc.Desktop`, MVVM (CommunityToolkit.Mvvm). The window only shows state; everything that
goes live runs via `Pfc.Show` to the engine (see `05-system.md`).

## Layout

```
┌──────────────────────────────────────────────────────────────────────────────────────┐
│ File  Edit  Live  Outputs  View  Help                                                │
│ [Search][Themes]      [Show][Edit][Bible]                  [Audience][NDI][Phones]   │
├──────────────┬─────────────────────────────────────────────────────┬─────────────────┤
│ SERVICES     │ SLIDE GRID of the selected item          (Show)     │ LIVE      10:14 │
│ LIBRARY      │ title · arrangement bar                             │ Aud Stream Stage│
│ ──────────── │ ┌────────┐ ┌────────┐ ┌────────┐ ┌────────┐         │ ┌────────────┐ ▪│
│ contents of  │ │ LIVE   │ │ Next   │ │        │ │        │         │ │  picture   │ ▪│
│ the chosen   │ │ Verse 1│ │ Chorus │ │ Verse 2│ │ Chorus │         │ └────────────┘ ▪│
│ source       │ └────────┘ └────────┘ └────────┘ └────────┘         │ live · next     │
│              │                                                     │ F1 F2 F3 F4     │
│ filter       │                                                     │ quick inputs    │
├──────────────┴─────────────────────────────────────────────────────┴─────────────────┤
│ Audience ● Stream ● Stage ●                               NDI ●   Phones ●   CCLI ●  │
└──────────────────────────────────────────────────────────────────────────────────────┘
```

One window with three workspaces: **Show**, **Edit** and **Bible**. The Live column stays in all three.

| Panel | Contents | Behaviour |
|---|---|---|
| Menu and tool bar | Every function has a menu item; the tool bar has search, themes, the workspaces and the Audience, NDI and Phones buttons | Menu item, button and shortcut run the same command; a disabled item says why |
| Source panel (left) | Services (newest first) and library (all songs, songbooks, texts, pictures); below, the contents of the chosen source with a filter | Choosing never changes what is live. Drag or `Alt+↑↓` to reorder. Remove asks nothing and can be undone for ten seconds |
| Slide grid (Show) | Slides of the selected item with section colour and name; views grid, text, list; arrangement bar | Click = live. Live slide: red ring and "LIVE"; next: dashed and "Next"; preview: amber |
| Live column (right) | One picture with tabs Audience, Stream, Stage (or all three), a rail with one button per layer, live and next text, clock, Blank, Logo, Clear text, Clear all, and tabs for stage message, name and role, notice and message | The rail shows what is on screen; a click clears that layer |
| Status bar | State per output, NDI, phones, CCLI, and "Restart engine" when an output failed | Green, grey, orange or red with a short text; a click opens the page |

On a narrow window (the preparer's laptop) the Live column becomes a strip above the slides.

## Live behaviour

- **Direct live** is the default: a click or key puts the slide live in the same tick (L1). There is no confirmation.
- **Preview mode** (preference): a column "Preview" appears; a click puts the slide in preview, `Ctrl+Enter` or *Take*
  puts it live. Remote actions always go straight live, also in preview mode.
- Changing the service or the arrangement never changes what is live; the live slide stays until the operator or a
  remote pages on. Coming back to a service carries on where it was left.
- After the last slide of an item, *next* goes to the first slide of the next item (proposal, V-UI-1; configurable:
  stop).
- A reading is automatically split over slides (verse boundaries, maximum lines per theme).
- The window of an output (Audience, Stream or Stage) only opens on the monitor chosen for it. When that monitor goes, the window closes and reopens when the
  monitor is back; it never moves to another monitor (see `03-outputs-and-ndi.md`).

## Shortcuts

| Key | Action |
|---|---|
| `→` / `Space` / `PageDown` | Next slide |
| `←` / `PageUp` | Previous slide |
| `↓` / `↑` | Next / previous item (without putting live) |
| `1`–`9` | Jump to verse 1…9; `R` chorus (refrein), `B` bridge |
| `F1` | Blank (black on all audience outputs) |
| `F2` | Logo |
| `F3` | Clear text layer (background stays) |
| `F4` | Clear all |
| `Ctrl+L` / `Ctrl+M` | Name and role / stage message |
| `Ctrl+Enter` | *Take* (preview mode only) |
| `Ctrl+N`, `Ctrl+E`, `Ctrl+F` | New service, edit this song, search the library |
| `Ctrl+1` / `2` / `3` | Show, Edit, Bible |
| `Ctrl+,` | Settings |
| `Ctrl+S` | Save the song (Edit workspace) |
| `Alt+↑` / `Alt+↓`, `Delete` | Move or remove the item (service list) |
| `Alt`, `Esc` | Open the menu; close a window or leave an input field |

Paging and jump keys do not work while a text field or menu has focus, or inside the Edit workspace; `F1`–`F4` always
work.

A Bluetooth presenter (clicker) sends `PageUp`/`PageDown` and therefore works without extra code.

## Other screens

| Screen | MVP contents |
|---|---|
| Edit workspace: song | Sections, the whole lyrics as one text with the resulting slides, title, authors, copyright, CCLI number, songbook and number, arrangements |
| Edit workspace: themes | Gallery in the tool bar with the themes that fit the selected item; editor with movable blocks on a canvas, templates per kind (songs, Bible texts, presentations) and a default theme per kind (section "Theme editor") |
| Bible workspace | Reference field, books, chapters, verses, passage as slides; add to service or show now; download free Bibles |
| Settings window | One window with a search field and pages General, Slides, Outputs (see `03-outputs-and-ndi.md`), Phones (code/QR, paired devices, revoke), Import, Central library, CCLI, Logs. Settings apply at once, outputs on Apply |
| Import from SongSelect | Own window, opened from File ▸ Import |

## Theme editor

A theme is made for songs, Bible texts, presentations, or everything (*General*). Its slide is a list of **blocks**, from back to front, on a
canvas of 1920 × 1080. What a block shows is fixed, so that every slide fills it in a predictable way:

| Kind | Blocks |
|---|---|
| Songs | text, title, authors, copyright, footer |
| Bible texts | text, reference, translation, footer |
| Presentations | text, title, subtitle; optionally a layout of its own for title slides |
| Every kind | slide number, own text, colour box, picture |

- Left the themes and the blocks of this theme (show, lock, order, copy, delete); in the middle the slide; right the properties of the block and of
  the theme. *New theme* starts from a template with a picture.
- On the canvas: click selects, dragging moves, eight handles resize. Blocks are pulled to the edges, the middle and the 5 % margins of the slide and
  to other blocks, with a guide line; Alt switches that off. Shift moves straight or keeps the proportions. Arrow keys move 1 pixel, with Shift 10.
  Escape puts a dragged block back. Undo, redo, copy and delete have the usual keys.
- A text block without content on a slide is left out, with its fill. A title without a title block stays in the main text, so nothing gets lost.
- An item without a theme of its own uses the default of its kind, else the general default.
- A theme from before the blocks keeps its look; it gets blocks when its layout is changed.
- Not in it: selecting several blocks at once, rotation, animation, several slides in one theme.

## Quality requirements for the UI

- UI response p95 ≤ 50 ms (L14); a live action costs p99 ≤ 5 ms on the UI thread (step A, L17).
- No modal dialog while live, except on exit.
- All texts via `.resx` (EN, NL, DE and FR), church terms from a fixed glossary.
- Fully operable by keyboard; contrast per WCAG AA in the dark theme (default: dark, so as not to light up the
  auditorium).
