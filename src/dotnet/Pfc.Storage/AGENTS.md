<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Storage

Purpose: the PfC library in one SQLite file (WAL): songs with FTS5 search, Bibles (Zefania XML import, verse-stream import for `Pfc.Bibles`, passage lookup), themes,
services, settings, CCLI usage log + CSV report, remote devices (token hashes only). Entry point: `LibraryDatabase.OpenAsync`.

Boundaries
- Schema changes are new steps in `Migrations` (versioned via `PRAGMA user_version`, forward-only). Never edit an applied step.
- All I/O is async and off the caller's thread. Nothing here may be called from the cue path or the UI thread's live actions (G-5):
  `Pfc.Show` works on in-memory snapshots; use `LibraryDatabase.CompileServiceAsync` to prepare one.
- Depends on `Pfc.Domain` only (plus Microsoft.Data.Sqlite). `SQLitePCLRaw.bundle_e_sqlite3` is pinned to a version without known advisories.
- Search: `unicode61 remove_diacritics 2`, prefix queries, songbook-number queries (`Ps 42`). The 10,000-song test guards the 50 ms budget.
- `sync_link` (migration 4, with `sync_pending` and `sync_local_only`) ties local items to the items of a central server
  (`db.Sync`); `SyncSession` writes an item and its link in one transaction.
- Tokens are never stored, only their SHA-256.
- `ServiceRepository.RestoreAsync` puts a deleted service back under its old id, so the usage log and the central link still fit.

Test: `dotnet test tests/Pfc.Storage.Tests` (uses temporary files; synthetic data only).
