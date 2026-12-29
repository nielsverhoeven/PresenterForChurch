# 07 — UI refresh: calmer colours, a real menu structure, one window

*2026-12-21. Niels asked for a better operator interface, strongly inspired by the colour scheme, navigation and menu
structure of a commercial reference he finds pleasant to use. This plan takes over the **principles** and not the
product: own names, own icons, own palette, own layout details. No text, artwork, icons or measurements are copied.
Where this file and `02-operator-ui.md` differ on layout or colour, this file wins; the live behaviour in
`02-operator-ui.md` does not change.*

![Sketch of the main window](images/07-main-window-sketch.png)

*Sketch, not a specification to the pixel. The words in the sketch are invented sample text.*

## What is wrong in version 0.1

| # | Observation | Consequence |
|---|---|---|
| 1 | No menu bar; four screens hide behind one unlabelled button | Functions are hard to find, shortcuts are invisible |
| 2 | Every panel is a rounded card with a border and a gap | Much space goes to frames; the window looks like a web page |
| 3 | Blue-black colours everywhere; panels hardly differ in brightness | Eye does not separate source, content and work area |
| 4 | Services sit in a drop-down, the library in tabs, search only covers songs | Preparing means switching all the time |
| 5 | Slides carry a small letter chip; sections all look the same | The operator has to read to find the chorus |
| 6 | Song editor, themes, outputs, phones and settings are five loose windows | Windows cover the live picture; no fixed place for settings |
| 7 | Three small previews below each other; the arrangement editor takes two rows all the time | The live picture is small, the grid loses height |

## Principles

1. **Three depths of neutral grey.** Tool bars lightest, lists darker, work area darkest. Slides are the only colourful
   surface. One blue for selection.
2. **Red means live, only live.** No section, button or badge uses red for anything else, except a real error.
   A live slide shows a ring *and* the word LIVE, never colour alone.
3. **Flat and dense.** No cards, no rounded panels; panels touch and are separated by a 1 px line. Rows are 28 px.
4. **Everything has a place in the menu bar**, with its shortcut beside it. A tool bar button, a context menu and a menu
   item that do the same share one command.
5. **One window, three workspaces**: Show, Edit, Bible. The Live column stays visible in all three, so preparing never
   hides what the congregation sees.
6. **Read left to right**: source, content, slides, live.
7. **Nothing dead.** No menu item, tab or button for a function that does not exist yet.

## Design tokens

Contrast calculated with the WCAG formula. Muted text and coloured text are not used on `Bg4`.

| Token | Value | Use |
|---|---|---|
| `Bg0` | `#161718` | Work area behind the slides, input fields |
| `Bg1` | `#232527` | Content lists, title and footer strips, status bar |
| `Bg2` | `#2E3134` | Source panel, Live column, inspector |
| `Bg3` | `#3A3E42` | Menu bar, tool bar, tab strips |
| `Bg4` | `#4A4F54` | Buttons, hover, selection without focus |
| `Line` / `LineSoft` | `#121314` / `#4A4F54` | Between panels / around controls |
| `TextStrong`, `TextNormal`, `TextMuted` | `#F4F5F6`, `#DADDE0`, `#B4B9BE` | 9.9, 7.9 and 5.4 : 1 on `Bg3` |
| `Accent` | `#1F6FD1` | Selection, active workspace, primary button (white text 4.9 : 1) |
| `AccentText` | `#8DBDFF` | Links, active icon, "next" outline |
| `LiveRed` / `LiveFill` | `#FF5A5F` / `#A3262C` | Ring and dot / filled button when an output state is on |
| `Ok`, `Warn`, `Bad` | `#4CC46A`, `#F0A03C`, `#FF8A8D` | Status |

Section colours (white text at least 5.2 : 1; every verse has the same blue, the number tells them apart):

| Verse | Chorus | Bridge | Pre-chorus | Intro and ending | Other |
|---|---|---|---|---|---|
| `#2C6CB0` | `#1C7A60` | `#7A4FC0` | `#9A4A8C` | `#756A1C` | `#5C636B` |

Type: Inter (bundled). 13 px body, 12 px secondary, 11 px semi-bold capitals for panel headers, 15 px for the item title,
22 px for the clock. Radius 4 px on controls, 0 on panels. Icons: own 24 × 24 line icons, 1.8 px stroke, drawn for this
project.

## Menu bar

`Alt` opens it. Items marked * are new functions; the others exist in 0.1.

| Menu | Items |
|---|---|
| File | New service (Ctrl+N), Open service ▸, Rename service, Delete service / New song, New text item* / Import ▸ (Songs and services, Bible) / Export usage report / Settings (Ctrl+,) / Exit |
| Edit | Search (Ctrl+F) / Edit this song (Ctrl+E) / Move item up, down (Alt+↑ ↓), Remove item (Delete) / Arrangement ▸ |
| Live | Next, Previous, Next item, Previous item / Blank (F1), Logo (F2), Clear text (F3), Clear all (F4) / Name and role (Ctrl+L), Stage message (Ctrl+M) / Preview mode, Take (Ctrl+Enter) / Stop at end of item |
| Outputs | Audience screen, Stream screen, Stage screen on/off* / Screens and NDI… / Phones… / Restart engine |
| View | Show (Ctrl+1), Edit (Ctrl+2), Bible (Ctrl+3) / Slides as grid, text, list* / Larger, smaller slides / Source panel*, Arrangement bar*, Live column* |
| Help | Shortcuts* / Open log folder / About* |

## Tool bar

Icon above a word, three groups. Left: Search, Themes. Then the workspaces Show, Edit, Bible (one is always active).
Right: Audience (on/off with a confirmed state, not a wish), NDI, Phones, each with a status dot and a small popover. The
output buttons Blank, Logo, Clear text and Clear all move to the Live column, next to the picture they change.

## Rules that stay

Direct live on click, preview mode as a preference, all shortcuts of `02-operator-ui.md`, no modal dialog while live, the
audience screen off until a monitor is chosen, no fallback to another monitor, EN, NL, DE and FR for every string, full keyboard
operation, UI response p95 ≤ 50 ms.

## Work packages

**UX0 goes first and alone**; it cuts the shared files into pieces. UX1 to UX7 then run in parallel, each on its own
files. UX8 closes.

```
UX0 ──► UX1  menu and tool bar        ─┐
    ├─► UX2  sources and contents      │
    ├─► UX3  slide grid and arrangement │
    ├─► UX4  live column               ├──► UX8 integration and review
    ├─► UX5  settings                  │
    ├─► UX6  edit workspace and themes │
    └─► UX7  Bible workspace          ─┘
```

### Rules for every package

- Read `CLAUDE.md`, this file, `02-operator-ui.md` and `src/dotnet/Pfc.Desktop/AGENTS.md` first. Start from the latest
  `main`. One branch and one pull request per package, title `feat(operator): …` (UX0: `refactor(operator): …`).
- **Touch only the files your package owns** plus new files in your own area. Need something in a shared file? Add it in
  your own partial class, style file or string file. If that is impossible, make the smallest possible edit and name it in the
  pull request.
- Strings go in your own `Resources/Areas/<Area>.resx` (EN) plus `.nl.resx`, `.de.resx` and `.fr.resx`, keys start with `<Area>.`. Tests go in your own test files.
- No edits to `logbook.md`, `decisions.md`, `README.md`, `docs/` or `AGENTS.md`: write in the pull request what UX8 must
  record. This is a deliberate exception to rule 5 of `CLAUDE.md`, to prevent merge conflicts.
- Use tokens, never a literal colour in a view or control.
- Live actions only through `ShowController.Execute`; no I/O on the UI thread.
- Icons are drawn for this project; do not copy an icon set or look at another product's artwork.
- Look at the screenshots yourself (`PFC_UI_SHOTS`, all four languages at least once, 1600 × 900 and 1000 × 700) and put them in the pull request
  description in words: what changed and what was checked.
- Done = all acceptance criteria shown by a test or a screenshot, `dotnet test` on the solution green, `reuse lint` green.

### UX0 — Foundation (first, alone)

**Goal:** new palette and a file layout in which seven people can work at once. Functions stay as they are.

- `Styles/Tokens.axaml` (all tokens above, section brushes), `Styles/Icons.axaml`, `Styles/Controls.axaml`, and an empty style file
  per area; `Styles.axaml` only includes them. Remove the card look; panels are flat.
- Cut `MainWindow.axaml` into user controls: `Views/Shell/MenuBarView`, `Views/Shell/ToolbarView`, `Views/Shell/StatusBarView`,
  `Views/Sources/SourcesView`, `Views/Slides/SlidesView`, `Views/Live/LiveColumnView`, `Views/Shell/BannersView` (error, pairing,
  prompt), and placeholders `Views/Edit/EditWorkspaceView`, `Views/Bible/BibleWorkspaceView`. Code-behind moves along. The window
  keeps layout, the window-level key handler and the preview timer. Panels are resizable with splitters.
- Workspaces: `Workspace` enum (Show, Edit, Bible) and `CurrentWorkspace` on `MainViewModel`. Each workspace view
  model has a constant `IsAvailable`; Edit and Bible start as `false` and the tool bar and menu hide them. UX6 and UX7 set their own to
  `true`, so they need no edit in the files of UX1.
- Cut `MainViewModel` into partial files: core, `.Live` (UX4), `.Screens` (UX5), `.Menu` (UX1), `.Edit` (UX6), `.Bible` (UX7).
- Fixed meeting points, so that packages can call each other before they are finished: `OpenSettings(SettingsPage page)` (opens the
  existing window of that page for now), `OpenSongEditorAsync` (existing window for now) and an empty `Views/Edit/ThemeGalleryView` that the
  tool bar hosts in the Themes popover (until UX6 the button opens the existing themes window).
- `Loc` reads, for every supported language (the multilingual work adds DE and FR and lands first), the existing table plus one table per area (`Shell`, `Sources`, `Slides`, `Live`, `Settings`, `Edit`, `Bible`);
  `ResourceTests` covers all of them and rejects duplicate keys.
- `KeyMap`: add Ctrl+N, Ctrl+E, Ctrl+`,`, Ctrl+1 to Ctrl+3. Keys without a working function do nothing.
- `UiPreferences`: add slide view (grid, text, list), tile width (number, taken over from S/M/L), arrangement bar on/off,
  source panel on/off, Live column on/off, panel widths, section colours (default = tokens).
- Split `ScreenshotTests.cs` per area; add a test that computes the contrast of every text and background pair above.

**Accept:** existing tests pass, changed only where a test names a moved file or control; every function of 0.1 is still
reachable; contrast test green; no literal colours left in views.

### UX1 — Menu bar, tool bar, status bar

**Owns:** `Views/Shell/*` except `BannersView`, `MainViewModel.Menu.cs`, `Styles/Shell.axaml`, strings `Shell`.

The menu bar and tool bar described above, with access keys, shortcuts and check marks; shortcuts window and About; the status
bar flat and compact. One button per output (Audience, Stream, Stage), with its screen and its NDI source in the popover: on, off or
"choose a screen first" (opens the Outputs page); see D24. Items disappear only by
design, otherwise they are disabled with a tooltip that says why.

**Accept:** every item in the table works or is disabled with a reason; the menu can be operated with the keyboard alone;
an open menu never lets `Space` or an arrow page the live slide, `F1`–`F4` still work; the commands behind menu, tool bar and
shortcut are the same objects (test).

### UX2 — Sources and contents

**Owns:** `Views/Sources/*`, `ServicePanelViewModel`, `LibraryViewModel`, `ServiceWorkspace`, `Pfc.Storage/SongRepository.cs`, `Styles/Sources.axaml`,
strings `Sources`.

Above: a source list with SERVICES (newest first, + for new) and LIBRARY (All songs, one entry per songbook, Texts and pictures as "add" actions, and Bible with
the existing reference field, which UX8 removes once the Bible workspace is in).
Below: the contents of the chosen source with a count, and a filter field at the bottom. Choosing a source never changes what
is live. Songs show number and title on one line. Drag a song into the service, drag to reorder, multi-select, context menus
(add to service, edit, move, remove, rename). `Ctrl+F` searches the whole library, whatever source is chosen.

**Accept:** a service of six items can be built with the mouse only and with the keyboard only; a list of 10,000 songs scrolls
smoothly and filters within 50 ms; reordering during a live slide leaves the live slide alone (test); removing asks no question but
can be undone from a bar with "Undo" for ten seconds.

### UX3 — Slide grid, views and arrangement

**Owns:** `Views/Slides/*`, `SlideGridViewModel` (with the arrangement view model), `Controls/SlideThumbnail.cs`, `Styles/Slides.axaml`, strings `Slides`.

Tiles with a footer bar in the section colour: slide number, full section name ("Verse 1", "Couplet 1"), short label. Live: ring and the
word LIVE; next: dashed outline and "Next"; preview: amber. Three views: grid, text only, list (small slide plus full text).
Slider for the tile size. Title strip with the item title, songbook number and buttons for arrangement bar and edit. The arrangement bar is
one row of coloured chips: drag to reorder, + to add, context menu to remove, a menu for the named arrangements and save as. Slide
context menu: put live, preview, edit this section, copy text.

**Accept:** the live slide is recognisable in a greyscale screenshot; the live slide scrolls into view when a phone pages on; section colours
come from the preferences; 200 slides render without a visible delay; changing the arrangement leaves the live slide alone (test).

### UX4 — Live column

**Owns:** `Views/Live/*`, `Views/Shell/BannersView`, `LivePanelViewModel`, `PromptViewModel`, `Controls/OutputView.cs`, `MainViewModel.Live.cs`, `Styles/Live.axaml`, strings `Live`.

One large picture with tabs Audience, Stream and Stage (double-click shows all three). Beside it a rail with one button per layer: text,
name and role, notice, message, all. A button lights up when its layer is on screen; a click clears it. Below: live and next
text, clock, the four output buttons with their keys. Below that tabs Stage message, Name and role, Notice, Message with an input and
Show / Clear; `Ctrl+M` and `Ctrl+L` open the right tab with the cursor in the field, and `Escape` returns to the slides. The prompt banner disappears;
error and pairing banners stay. The narrow layout keeps a strip above the slides.

**Accept:** every clear layer in `Pfc.Show` can be cleared separately and shows its state (test); "No signal" still appears; the preview costs no more
CPU than in 0.1 (measure and report); no tab for timers, sound or macros.

### UX5 — Settings in one window

**Owns:** `Views/Settings/*` (new), the existing `SettingsView`, `OutputsView`, `RemoteView` and their view models, `Styles/Settings.axaml`, strings `Settings`,
`MainViewModel.Screens.cs`.

One window with a side list, a search field and pages: General (language, preview mode, stop at end), Slides (transition, section colours, logo), Outputs
(per output its screen, monitor, NDI source and name, state per output, restart engine), Phones (pair, devices, revoke), Import (songs, services, Bible), CCLI (licence, usage report), Logs. Rows
with a name, one line of explanation and the control on the right. Settings apply at once, except the outputs, which keep Apply. Each page can be
opened directly: `OpenSettings(page)`; the old commands for Outputs and Remote call it.

**Accept:** every setting of 0.1 is there; the safety rules for the audience screen are unchanged (existing tests); searching "NDI" or "taal" leads to the right page; an
import can run while the window is closed and reports the result.

### UX6 — Edit workspace and themes

**Owns:** `Views/Edit/*`, `SongEditorView`, `ThemesView`, `SongEditorViewModel`, `ThemesViewModel`, `ThemeCache`, `Styles/Edit.axaml`, strings `Edit`,
`MainViewModel.Edit.cs`.

Editing a song happens in the main window. Left: the sections with their colour, as small slides. Centre: two halves, the full lyrics as text on the
left and the resulting slides on the right, updated while typing. Right: an inspector with tabs Song (title, authors, copyright, CCLI, songbook), Section (kind,
number) and Arrangements. Unsaved changes are visible and never lost by switching workspace. Themes: a popover from the tool bar with a gallery of pictures; a click
applies the theme to the selected item, "Edit themes" opens the theme editor in the same workspace.

**Accept:** paste a whole song with blank lines and section headings and get the right sections (test EN, NL, DE and FR headings); editing the live song does not change the live slide until
the operator goes to a slide again (test); while typing, letters and arrows never page, `F1`–`F4` do work.

### UX7 — Bible workspace

**Owns:** `Views/Bible/*`, `BibleViewModel` (new), `Pfc.Storage/BibleRepository.cs`, `Styles/Bible.axaml`, strings `Bible`,
`MainViewModel.Bible.cs`.

A bar with translation, reference field and previous / next passage; below it a book list, chapters and verses to click; right of that the passage as slides in
the current theme. Click a verse, Shift+click a range. Buttons: Add to service; Show now, which adds the passage after the live item and puts it live. Without a Bible: one sentence and a button to the
import page.

**Accept:** typing a reference and pressing Enter shows the passage within 50 ms on a full Bible; a range across chapters works or is refused with a clear message; tests use the
demo Bible only.

### UX8 — Integration and review (last)

**Owns:** everything, after UX1 to UX7 are merged.

Walk through workflows W1 and W2 of `01-product.md` with mouse and with keyboard alone; fix seams between the packages; remove old views, styles and strings that nobody uses;
accessibility check (contrast, names for screen readers, focus order); measure UI response; new pictures in `docs/images`; update `README.md`,
`docs/getting-started.md`, `02-operator-ui.md`, `AGENTS.md`, `logbook.md` with the notes from the pull requests. Independent review for look and feel, including that
nothing resembles another product too closely (names, icons, texts).

## For Niels to review

The choices that he may want to turn around: chorus green and red reserved for live; Blank and Logo next to the live picture instead of at the
top; settings, outputs and phones in one window; the Live column visible while editing.

## Not in this plan

Timers, sound, video, macros, a free-form slide editor, a media library and a stage layout editor. They need functions the engine does not have yet and
get a place in this structure when they are built.
