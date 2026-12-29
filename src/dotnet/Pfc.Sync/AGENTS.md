<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Sync

Purpose: the application side of library sync with PfC Central (design `08-central-server.md`). `CentralClient` speaks
sync protocol v1 over HTTP; `SyncEngine` connects, pulls changes into the library and pushes local songs and themes.

Boundaries
- Depends on `Pfc.Central.Contracts`, `Pfc.Domain` and `Pfc.Storage` only. It knows nothing about the UI or the show.
- All I/O is async and off the caller's thread, and cancellable. Nothing here may be called from the cue path (G-5) or
  change what is live (G-6).

Invariants
- Applying is idempotent: the same page, or a run repeated after an interruption, changes nothing twice.
- A library item and its `sync_link` are written in one transaction (`db.Sync.TransactionAsync`). Bibles are the
  exception: importing again under the same translation id replaces, so the link is written afterwards.
- An incoming song or theme without a link is first matched with an unlinked local one of the same content (a theme's
  picture is compared by its bytes), so a library that is already on both sides is not doubled.
- A server with another id, or with a revision counter below what this computer saw (restored from a backup), is read
  from the start. After a complete pull a link with revision 0 means the server does not have the item: it is sent.
- Pictures of a theme (background and `ThemeBlock.MediaId`) are media: before a push the ones that exist only here are uploaded.
  `PushRequest.KnowsBlockPictures` tells the server that a missing id is meant; without it (an older version) the server keeps the id it has.
- Services, deletions, items that failed and services with a missing reference are kept in `sync_pending`. Missing
  referenced items are read again from the start of the change list (`kinds` filter). An item the disk or library fails
  on three runs in a row is set aside there so that the rest goes on. Unreadable items are held until the version of
  the application changes.
- Conflicts never lose text: the server version wins and the local one is saved as "... (local copy)", marked
  local-only (`sync_local_only`): it is not sent while unchanged. Editors use `LocalEdits` for the same rule.
- Something deleted on the server stays here when a local service uses it or it was changed here; it is then not sent back
  while unchanged.
- Files under `central-media` are never deleted during a run: they are recorded as obsolete and removed at the start of
  a later run when no theme, service, logo setting or link shows them. Stored paths follow a moved library folder, and
  missing media files are downloaded again.
- A push stores the new id (revision -1) and the hash of what is sent before sending, so a lost answer gives neither a
  duplicate nor a false conflict. The built-in default theme is never sent. Deletions are never sent to the server.
- File transfers are given up after 60 seconds without a byte.

Test: `dotnet test tests/Pfc.Sync.Tests` (an in-memory fake server; invented placeholder content only).
