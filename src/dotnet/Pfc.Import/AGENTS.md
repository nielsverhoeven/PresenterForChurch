<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Import

Purpose: import the song library of the legacy system (`Songs.db` + `SongWords.db`, RTF lyrics) and its schedules (zip archives
with a SQLite `main.db` and a `media` folder) into the PfC library as songs and services, report what happened, and export
OpenLyrics 0.9. Library plus console tool `pfc-import`.

    pfc-import --legacy-data <folder> --library <file.db> [--schedules <folder|file>] [--media-dir <dir>]
               [--report <file.md>] [--export-openlyrics <dir>] [--dry-run]

- `LegacyReader`: songs; finds the data folder below any folder of the legacy profile tree (newest, outside backup folders).
- `LegacyScheduleReader`: one schedule file → items with slides (visible text boxes, pictures by archive entry).
- `ScheduleImport`: items → `SongItem` (by the song's item uid), `BiblePassageItem` (when the translation is loaded),
  `TextSlidesItem`, `ImageItem`; pictures are copied to the media folder (default `media` next to the library); a full-slide
  picture behind text becomes a theme named "Imported background: ...". Video and slide-show items are reported only.

SongSelect (`analysis/ccli-integration.md`)
- `SongSelectFile`: reads what a signed-in SongSelect user downloads (lyrics text, `.usr`, ChordPro) or copies, into a `Song`
  with authors, copyright, CCLI song number and source key `ccli:<number>`. `SongSelectDownloadWatcher` reports new downloads in
  a folder; `SongSelectImporter` adds the song or replaces the one with the same number.
- This code never talks to the SongSelect site: no requests, no page reading. Keep it that way (terms of use).

Boundaries
- The legacy files are opened read-only and never modified; the custom collation `UTF8_U_CI` is registered on the connection.
- Own tolerant RTF reader (`RtfReader`); no third-party RTF library.
- Re-running is idempotent: songs are matched by `SourceKey` (`legacy:<rowid>`); services by the setting
  `legacy_import.schedule.<hash of the file path>`, so a re-run replaces only services an earlier import made from that file.
- A dry run writes nothing: no library, no media folder, no themes.
- The report lists titles and reasons, never lyric or Bible text. Real legacy data and real reports stay outside every repository.
- Tests build synthetic legacy databases at test time (no binary fixtures, no real lyrics).

Test: `dotnet test tests/Pfc.Import.Tests`
