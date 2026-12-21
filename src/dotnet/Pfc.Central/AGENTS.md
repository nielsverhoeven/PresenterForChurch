<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Central — the central server

Purpose: `pfc-central`, the shared library of a church: web UI (Blazor, interactive server) and sync API v1 in one process
(design `design/08-central-server.md`; wire types in `Pfc.Central.Contracts`).

| Folder | Contents |
|---|---|
| `Persistence/` | `CentralDbContext` (SQLite or PostgreSQL), entities, schema creation and how upgrades are added |
| `Services/` | What pages and the API call: `LibraryStore`, `BlobStore`, `BibleFileReader`, `UserService`, `DeviceService`, `AuditLog` |
| `Auth/` | Cookie sign-in of people, bearer tokens of devices, policies `Viewer`, `Editor`, `Admin`, `Device`, `DeviceWrite` |
| `Api/`, `Web/` | Sync endpoints; sign-in, sign-out and setup posts, security middleware |
| `Components/` | Blazor shell. `/login` and `/setup` are static forms (`[ExcludeFromInteractiveRouting]`) |

Invariants
- **Single writer.** Every write to the database or the blob folder holds `WriteGate` (not re-entrant). One instance only.
- **Revision.** Items are written only through `LibraryStore`, which raises the counter in the same transaction. The change feed
  stays gap-free only that way.
- **Canonical payloads.** Stored JSON and content hash come from the typed record and `CentralJson`.
- **Hashes only** for device tokens, enrolment codes and the setup code. Logs and the audit trail hold no tokens, codes
  (except the one-time setup code at first start), passwords or lyrics.
- **No `HttpContext` in services.** The actor is passed in (e-mail address of a person, `device:<name>` for a device).
- Services do not check roles: every page and endpoint states its policy, and every action of an interactive page that changes
  something must be behind `Editor` or `Admin`.
- Times come from the injected `TimeProvider`.
- The CSP allows no inline script: no `<ImportMap />`, no inline `<script>`.
- Search folding has its own table: `string.Normalize` does nothing under invariant globalization.

Run from source: `dotnet run --project src/dotnet/Pfc.Central` (Development allows plain HTTP; data in `data/` here). The first start
writes the setup code to the console.

Test: `dotnet test src/dotnet/tests/Pfc.Central.Tests`. To run the store and API tests on PostgreSQL as well:
`docker run -d --rm -e POSTGRES_PASSWORD=test -p 54329:5432 postgres:17-alpine`, then set
`PFC_CENTRAL_TEST_POSTGRES='Host=127.0.0.1;Port=54329;Username=postgres;Password=test'`. Each test makes and drops its own database.
