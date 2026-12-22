<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Import.Songs

Purpose: everything about reading song texts that the desktop application and the central server must do in the same way.
Depends on `Pfc.Domain` only; no storage, no user interface, no network. Namespace `Pfc.Import`.

- `SongSelectFile`: reads what a signed-in SongSelect user downloads (lyrics text, `.usr`, ChordPro) or copies, into a `Song`
  with authors, copyright, CCLI song number and source key `ccli:<number>`.
- `LyricsParser`: section labels and plain lyrics text. When the text labels its verses, a block without a label belongs to the section before it (a blank line there was the end
  of a slide); otherwise such a block is a verse of its own.
- `SongSelectMerge.Into(existing, imported)`: the song that results when a download meets a song with the same CCLI song
  number (keeps id, origin, songbook, language and the arrangements that still fit).

Rules
- This code never talks to the SongSelect site: no requests, no page reading. Keep it that way (terms of use).
- Finding the existing song and storing the result belong to the caller (`Pfc.Import.SongSelectImporter` for the local
  library, `Pfc.Central.Services.SongSelectImportService` for the server). A new rule for both goes here, not in a caller.
- Tests: `tests/Pfc.Import.Tests` (`SongSelectTests`, `SongSelectMergeTests`, `LyricsParserTests`), invented text only.
- `Pfc.Central/Dockerfile` copies this project by name; a new dependency of this project must be added there too.
