<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Import

Purpose: import the song library of the legacy system (`Songs.db` + `SongWords.db`, RTF lyrics) into the PfC library, report what
happened, and export OpenLyrics 0.9. Library plus console tool `pfc-import`.

    pfc-import --legacy-data <folder> --library <file.db> [--report <file.md>] [--export-openlyrics <dir>] [--dry-run]

Boundaries
- The legacy files are opened read-only and never modified; the custom collation `UTF8_U_CI` is registered on the connection.
- Own tolerant RTF reader (`RtfReader`); no third-party RTF library.
- Re-running is idempotent: songs are matched by `SourceKey` (`legacy:<rowid>`).
- The report lists titles and reasons, never lyric text. Real legacy data and real reports stay outside every repository.
- Tests build synthetic legacy databases at test time (no binary fixtures, no real lyrics).

Test: `dotnet test tests/Pfc.Import.Tests`
