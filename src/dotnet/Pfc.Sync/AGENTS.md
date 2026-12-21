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
- Services, deletions and items that failed are kept in `sync_pending` until they are applied.
- Conflicts never lose text: the server version wins and the local one is saved as "... (local copy)".
- Something deleted on the server stays here when a local service uses it or it was changed here; it is then not sent back
  while unchanged (`sync_local_only`).
- A push stores the new id (revision -1) before sending. Deletions are never sent to the server.

Test: `dotnet test tests/Pfc.Sync.Tests` (an in-memory fake server; invented placeholder content only).
