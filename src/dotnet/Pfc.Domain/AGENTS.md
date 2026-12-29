<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Domain

Purpose: the domain model and the pure slide generation. Song, Bible (books, `BibleReference` parser for Dutch and English),
Theme, Service and service items, `SlideGenerator` (song/passage/text/image + theme → slides), `ServiceCompiler`
(service + `IServiceContent` → `CompiledService`, the snapshot `Pfc.Show` works on).

Themes: `ThemeBlocks.cs` (`Theme.Blocks`, null for themes from before the blocks; `ThemeLayout.Resolve` gives the blocks of one slide with
their text, used by the engine client, the thumbnails and the web pages) and `ThemeTemplates.cs`. `ThemeLayout.WithBlocks` keeps the older
properties in step. The content hash of the sync is made of the JSON: a new property of `Theme` or `ThemeBlock` must be left out at its
default value (`JsonIgnore`), otherwise every existing theme looks changed (`PullTests` guards the names).
`ThemeEditing/` is the theme editor without its screen: `ThemeDraft` (one immutable `Theme`, replaced by every change; undo, selection, limits),
`BlockGeometry` (dragging, guides) and `ThemeSample`. The desktop application and the web pages both use it.

Songs over outputs: `SongDivision` divides a section by the number of lines per output (`SongLines`). `Slide.Text` is the click (the
output with the fewest lines); `Slide.Views` holds what each output shows and is null when they all show just the click.

Boundaries
- No dependencies beyond the BCL; no I/O, no clocks, no static mutable state. Everything is a pure function or an immutable record.
- Does not know storage, UI, the engine or the wire format.
- Records here are persisted as JSON by `Pfc.Storage` (System.Text.Json); renaming a property is a storage migration.
- No real lyrics or licensed Bible text in tests: invented placeholder text only.

Test: `dotnet test tests/Pfc.Domain.Tests`
