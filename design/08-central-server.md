<!-- SPDX-License-Identifier: GPL-3.0-only -->
# 08 — Central server and library sync

*Version 0.1, 2026-12-21. Asked for by Niels (session 13). Status: built together with this document, for review.*

## Purpose

One place where a church keeps its shared library, **songs, Bibles, themes and media**, and prepares its
**services**. People manage it in a browser; every computer that runs the PfC application pulls it in and can work without the network afterwards.
The server is a separate program, **PfC Central**. It is not needed to run a service: the application keeps its own
library file and only talks to Central when it synchronises (never on the cue path, G-5).

```
 browser ──HTTPS──▶ ┌──────────────── PfC Central ────────────────┐
 (people)           │ Blazor UI  │  sync API /api/sync/v1  │ auth  │
                    │ library store (items + revisions) │ blobs    │
 PfC app ──HTTPS──▶ └───────────────────────────────────────────────┘
 (device token)        SQLite or PostgreSQL        files on disk
```

## Decisions taken while building (for Niels to review)

| # | Choice | Why |
|---|---|---|
| CS1 | **Central is the source of truth; the application keeps a full local copy.** Sync is pull first. A device that was given write permission may also send its own songs and themes up | The operator PC must work offline; the existing local library (after the legacy import) has to get to the server somehow |
| CS2 | **.NET 10, ASP.NET Core, Blazor (interactive server rendering)** in one process: UI, API and storage. Projects `Pfc.Central`, `Pfc.Central.Contracts`, `Pfc.Sync` in `Pfc.sln` | Asked for; one container to run; reuses `Pfc.Domain` records as the payload of songs and themes |
| CS3 | **Database: SQLite by default, PostgreSQL as an option** (Entity Framework Core, the same model). Media and Bible files are stored as files, addressed by their SHA-256 | SQLite needs nothing extra in Docker. Azure App Service keeps `/home` on a network share where SQLite cannot lock its file (Microsoft's own guidance), so on Azure the database is PostgreSQL |
| CS4 | **People sign in with an account that has one or more roles; applications sign in with a device token.** An account is either local (e-mail and password) or comes from an identity provider through OpenID Connect (any standards-following provider by configuration: a self-hosted one now, Microsoft Entra ID later). A device token is obtained once with an enrolment code that an admin creates | Niels asked for accounts with roles and rights and for an identity provider; keeping local accounts means a broken provider never locks the church out; a device can be revoked on its own |
| CS5 | **One instance.** Writes are serialised in the process and get one increasing revision number | Keeps the change feed gap-free with little machinery. Scale-out is not needed for one church and is refused in the deployment notes |
| CS7 | **Services are prepared on the server and run in the application.** A service marked *Ready* is pulled into the application as a normal service; the application does not send services up | The model of a local service is smaller than the central one (no notes, times or people), so a round trip would lose data; preparing at home and running in church is the use that was asked for |
| CS6 | **Conflicts never lose text.** When a device sends a change to an item that changed on the server in the meantime, the server version wins and the device keeps its own version as a separate local copy, named in the sync report | Simple to explain; nobody has to resolve a merge during a rehearsal |
| CS8 | **A library API next to the sync protocol** (`/api/v1`, `docs/api.md`), opened with personal API keys that follow the roles of their owner. Changing an item needs the revision that was read | The sync protocol is for whole libraries on enrolled computers; other programs want one song or one service, in the name of a person. The revision keeps two editors from overwriting each other unseen |
| CS9 | **The MCP server is a separate program** (`Pfc.Central.Mcp`, `docs/mcp-server.md`) that only uses the library API. It runs on someone's own computer (standard input and output) or as a server (HTTP), where every client sends its own key | Anyone can host it, also when the central server is run by someone else; the central server gets no extra code to expose. No accounts, uploads or theme editing through it |

Not in this version: sending services made in the application up to the server, Azure Blob
Storage for media, a media browser in the desktop application (media arrives in a local folder; the media building
block B06 will use it), deleting central items from the application, more than one congregation per server, a
translated web UI (English only).

## What is stored

Every managed thing is an **item**: `id` (GUID), `kind` (`song`, `theme`, `bible`, `media`, `service`), `name`, a JSON `payload`,
an optional **blob** (file) and a `revision`. Every create, change or delete takes the next revision number of the
server. A delete leaves a tombstone (the item without payload, `deleted = true`), so devices learn about it.

| Kind | Payload | Blob |
|---|---|---|
| `song` | The fields of `Pfc.Domain.Song` without the local id and source key | — |
| `theme` | `Pfc.Domain.Theme` without the local id and image paths (of the background and of picture blocks), plus `backgroundMediaId` (a `media` item) | — |
| `bible` | Translation id, name, language, licence note, number of verses, format (`zefania-xml`) | The Bible file |
| `media` | File name, media type (`image`, `video`, `audio`, `other`), width and height for images, tags | The file |
| `service` | Name, date, start time, status (`draft`, `ready`), default theme, notes, people (role and name), and the ordered items: song (+ arrangement), Bible passage, text slides, media; each with an optional theme and an operator note. Items point to other items by central id | — |

Blobs are stored once per SHA-256 hash under `<data>/blobs/ab/cd/<hash>` and are deleted when no item uses them.

Next to the items: users, devices (token hash only), enrolment codes (hash only), an audit trail (who changed what,
when; no content) and server state (server id, revision counter, schema version).

## Sync protocol v1

JSON over HTTPS under `/api/sync/v1`. Camel-case property names, enums as strings, times in ISO 8601 UTC. The types
are in `Pfc.Central.Contracts`. Every call except `enrol` carries `Authorization: Bearer <device token>`. Errors are
`{ "code": "...", "message": "..." }` with a matching HTTP status.

| Call | Does |
|---|---|
| `POST /enrol` `{code, deviceName, appVersion}` | Exchanges a single-use enrolment code (valid 15 minutes) for `{deviceId, token, serverId, serverName, canWrite}`. Rate-limited; a wrong code is `401 invalid_code` |
| `GET /info` | `{serverId, serverName, protocol, latestRevision, canWrite, maxBlobBytes, language}`; `language` is the preferred language of the church (an older server leaves it out) |
| `GET /changes?since=<cursor>&limit=<n>&kinds=song,theme` | Items with `revision > since`, ascending, at most `limit` (default 200, maximum 500): `{serverId, items[], nextCursor, hasMore, latestRevision}`. Each item is its **current** state, once |
| `GET /blobs/{hash}` | The file; supports ranges and `ETag` |
| `PUT /blobs/{hash}` (write) | Uploads a file; the server checks the hash and the size limit. `201`, or `200` when it was there already |
| `POST /items` (write) `{items:[{id, kind, baseRevision, delete, payload, blobHash}]}` | At most 100 per call. Per item `accepted` (new revision), `unchanged`, `conflict` (with the current server item) or `rejected` (with a message). `baseRevision` is the revision the device last saw, 0 for a new item |

Rules
- **Cursor.** The application stores `nextCursor` per server. It starts at 0. Because writes are serialised (CS5), an
  item with a lower revision can never appear after a higher one was handed out.
- **Page size.** A page also ends once its payloads reach 8 MB, so a page may be shorter than `limit`; follow `hasMore`.
- **Server identity.** `serverId` is a GUID made when the database is created. When it differs from the one the
  application remembers (other server, or the database was reset), the application starts again from cursor 0 and
  matches items by id.
- **Idempotent.** Applying the same page twice gives the same result; a push with the same content is `unchanged`.
- **Deletes** from a device are refused in v1 (`rejected`, `delete_not_allowed`): removing something for the whole
  church is done in the web UI.
- **Limits.** Payload at most 1 MB per item, blob at most `Central:MaxBlobMegabytes` (default 200).
- **Version.** A breaking change becomes `/api/sync/v2`; v1 keeps working while applications in the field use it.
  Unknown item kinds and unknown properties are ignored by the application.

## The application side

`Pfc.Sync` is the client: `CentralClient` (HTTP) and `SyncEngine` (applies changes to the library). New in the
library file (migrations 4 and 5): `sync_link` (kind, local key, central id, revision, content hash, hash sent),
`sync_pending`, `sync_local_only` and the sync settings.

One sync run, off the UI thread and never while it would block a cue:
1. **Clean-up.** Leftovers of interrupted transfers are removed, and media files that became obsolete in an earlier run
   and that no theme, service, logo setting or link shows. A run itself never deletes a media file.
2. `info`. The change list is read from 0 when the server id changed, when the server's revision counter is below what
   this computer saw (**restored from a backup**), or when the application version changed (items it could not read
   before). Stored paths into the `central-media` of a moved library folder are corrected, and media files that are
   missing are downloaded again; neither counts as a local change.
3. **Pull** pages of changes until `hasMore` is false. Songs and themes are written to the library and linked. An
   incoming song or theme without a link is first **matched with an identical unlinked local one** (by content; a
   theme's picture by its bytes) instead of added. A Bible is downloaded and imported when its hash changed (replacing
   a locally imported one with the same id is reported); media files go to `<library folder>/central-media/`;
   a tombstone removes the linked local item (a song, theme or Bible that a saved service uses is kept and reported).
   A service with status `ready` becomes a local service whose items point to the local songs, themes and media
   files; a `draft` is skipped (and removed again when a service goes back to draft and was not changed locally, else
   kept and reported). A service that points to something that is not here stays pending: the missing items are asked
   for again (`changes?since=0&kinds=...`) and what is still missing is reported at every run.
   When the operator changed a pulled service locally and it changes on the server too, the local one is kept as
   "*name* (local copy)".
4. **Push** (only when the device may write and the operator switched "send my changes" on; connecting switches it off):
   local songs and themes that have no link, whose content hash differs from the linked one, or that the server turns
   out not to have (reset or another server, or `not_found`), are sent. The built-in default theme and unchanged
   "(local copy)" items stay on the computer. `conflict`: the server version is applied and the local version is saved
   again as "*title* (local copy)", unlinked and marked local-only. The hash that is sent is stored first, so a lost
   answer followed by another edit is not a conflict.
5. The themes in memory are reloaded (also after a stopped run); when the open service changed, the desktop reads it
   again without touching what is live. The report (pulled, pushed, conflicts, skipped, errors) is kept for the
   settings page.

An edit never overwrites what a sync changed underneath: the service, song and theme editors save it as
"*name* (local copy)" and say so.
The pictures of a theme, the background and those in blocks, are `media` items: a push uploads the ones that are only on
the computer, a pull downloads them.
An item the disk or library fails on in three runs in a row is set aside (reported at every run) so that it does not block the others. File transfers are given up after 60 seconds without a byte.

The device token is stored in the library settings next to the other application settings; the library file is
the operator's own. The application refuses `http://` addresses except for `localhost`.

**Desktop UI:** one page "Central library" in the settings window: server address, enrolment code, *Connect*, *Sync now*, "sync when the application starts", "send my
changes", the last result, *Disconnect*.

## Front-end design

Plain, quiet pages that work on a laptop and on a phone held upright: a fixed bar on the left (a bottom bar on a
phone) with **Services, Songs, Bibles, Themes, Media** and, for admins, **Devices, Users, Activity**; everyone has
**My account**. Every list has
a search box, shows who changed a row last, and opens an editor on the same page. Colours follow the application's
dark theme with one accent colour; nothing depends on colour alone.

### Making a theme

The theme editor works like the one in the application (`design/02-operator-ui.md`, "Theme editor"): the slide with the
blocks, the list of blocks, and an inspector with the pages *Block* and *Theme*. A new theme starts from a template for
songs, Bible texts, presentations or general use. Both editors work on the same `Pfc.Domain.ThemeEditing.ThemeDraft`, so
undo, limits and guides are equal. A drag is drawn in the browser and sent to the server when it ends, so a slow connection does
not make it stutter. The slide is an approximation: the browser breaks lines with its own fonts, the engine decides.

### Managing a service

The list shows upcoming services first (date, name, status, number of items, warnings), then past ones.
*New service* starts empty or as a copy of an earlier service. One service is one page with a header and tabs, so
that each aspect has its own place and several people can each do their part:

```
┌ Sunday morning · 2027-01-03 · 10:00            [Draft ▾]  [Duplicate] [Delete] ┐
│ Order │ Songs │ Readings │ Look │ Media │ People & notes │ Check               │
├────────────────────────────────────────────────────────────────────────────────┤
│  1  ≡  Welcome                    text · 1 slide            theme: default  ⋮ │
│  2  ≡  Song 12 "Title"            verses 1, 3 + chorus      theme: default  ⋮ │
│  3  ≡  John 3:16-21               translation ABC                           ⋮ │
│  4  ≡  Announcements              text · 3 slides           note: after offering│
│  [+ Song] [+ Reading] [+ Text] [+ Media]                                       │
└────────────────────────────────────────────────────────────────────────────────┘
```

| Tab | What is managed there |
|---|---|
| **Order** | The order of service: add, reorder (drag, or up/down buttons for keyboard and phone), remove; per item a theme and a note for the operator. Adding a song searches the library by title, first line or songbook number |
| **Songs** | Only the songs of this service: choose the arrangement or the verses, read the slides as they will be cut, open the song to correct a text |
| **Readings** | The passages: translation and reference, checked against the Bibles on the server, with the verses shown |
| **Look** | The default theme of the service and the items that deviate from it, with a small preview |
| **Media** | The pictures and other files this service uses; files dropped or chosen here (or on *Order*) go to the media library and to the order |
| **People & notes** | Start time, who does what (free role and name pairs) and general notes for the team |
| **Check** | What is missing before the service is *Ready*: items that point to something deleted, a reading in a translation that is not on the server, songs without a licence number; and the list of songs with their licence numbers for reporting |

Status *Draft* keeps a service on the server; *Ready* sends it to the applications at their next sync. The page
saves each change by itself and says so; two people editing the same service get the newest version with a notice
instead of overwriting each other silently (the revision is checked on save).

## Language

An administrator sets the **preferred language of the church** (English, Dutch, German or French) at first setup or on
the Settings page. It is only a default: every person can choose another one.

- **Web pages** (the library and service pages are still English). The own choice under "My account" goes first, else the church's language. Before signing in, the choice
  made with the buttons on the sign-in page goes first (a cookie). Someone who follows the church follows a later change too.
- **Application.** The server gives the language with `info`; the application keeps it with the other sync settings. A
  language chosen in the application's own settings goes first, else the church's language, else English. A change
  shows at the next start of the application. After *Disconnect* the church's language no longer counts. A computer where a
  language was chosen before this existed keeps it.
- Error messages of the sync API stay in English; the phone app is not covered by this setting.

## Security

- All traffic is HTTPS: TLS ends at the reverse proxy or at Azure; the server honours forwarded headers only when
  `Central:TrustForwardedHeaders` is on and refuses plain-HTTP API calls in production.
- Passwords: PBKDF2 through the framework's password hasher. There is no lock-out, which anyone who knows an address
  could use to keep that person out: after 5 failures in a row an address is looked at only once per 1, 2, 4 … 30 seconds,
  attempts in between are refused without checking the password and without extending the wait ("Too many attempts; try
  again in a moment"), and unknown addresses behave the same. Someone who keeps guessing can still be first to most of
  those moments. Sign-in, sign-out and enrol are rate-limited per client address (IPv6 per /64); the sign-in forms take at
  most 64 KB. Cookies are `HttpOnly`, `SameSite=Lax`, `Secure`; forms carry antiforgery tokens.
- **Sessions.** A password sign-in ends after 12 hours without use and 24 hours after signing in at the latest; a sign-in
  through the identity provider lasts 12 hours. Signing out also ends the other open tabs, which are checked every minute.
- Device tokens are 256 random bits, shown never, stored as SHA-256. Enrolment codes are single use and expire.
- First start: the admin account comes from `Central:Bootstrap:AdminEmail` and `...:AdminPassword`, or, when those are
  not set, from a one-time setup code written to the server log and asked for at `/setup`. When no administrator can
  sign in, `Central:Bootstrap:Recover=true` makes that account an enabled admin with that password at start (audit:
  "recovered"; the log warns to remove the setting).
- **Roles and rights.** An account has any of four roles; the table is in one place in the code (`RolePermissions`).

  | Right | Viewer | Library editor | Service planner | Admin |
  |---|---|---|---|---|
  | Read the library and the services | yes | yes | yes | yes |
  | Change songs, Bibles, themes, media | | yes | | yes |
  | Create and change services | | | yes | yes |
  | Devices, accounts, activity, settings | | | | yes |

  An account without a role can sign in but sees only a page that says so. The last enabled admin cannot be removed,
  disabled or demoted; with an identity provider switched on, neither can the last one that has a password.
- **Identity provider (OpenID Connect).** Authorization code flow with PKCE. An account is found by issuer and
  subject, else linked by a verified e-mail address, else created. Roles come from a claim (`groups` by default)
  through a configured map, and are then refreshed at every sign-in; without a map an admin gives the roles in the
  Users page. The first admin through the provider needs a mapping to Admin; nobody becomes admin by being first.
  Local sign-in can be switched off, with a way back in for admins (`BreakGlassLocalAdmin`) for when the provider is
  down. An account created with an address the provider did not vouch for is marked on the Users page. Settings are under `Central:Oidc` (see `docs/central-server.md`).
- **Profile photo.** Everyone sets their own under **My account**: a JPEG of 256 x 256 that the browser cuts out, in the
  database table `user_photos` (not in the blob folder, which belongs to the library). Only the person and
  administrators can fetch it. It is not taken from the identity provider and not sent to applications.
- **API keys.** 256 random bits behind the prefix `pfc_`, shown once, stored as SHA-256; at most 20 per person, optionally
  read only and with an end date. Roles are looked up at every call. Keys open only `/api/v1`, where neither the cookie nor a device
  token counts, so another site cannot use someone's browser. 600 calls a minute per client address.
- **MCP server.** Over HTTP it refuses to start with a key of its own unless an identity provider stands in front of it. The key goes
  only to the configured address (HTTPS, no redirects) and never into messages or logs.
- **Licensed content.** Bible translations and song texts are usually under licence. The server only gives them to
  signed-in people and enrolled devices of the same church; it has no public pages. The church stays responsible
  for its licences, as with the application itself.
- The audit trail records the actor, the action and the item name, never lyrics or tokens.

## Configuration

Standard ASP.NET Core configuration (`appsettings.json`, environment variables with `__`):

| Key | Default | Meaning |
|---|---|---|
| `Central:ServerName` | `Presenter for Church Central` | Shown in the UI and to the application |
| `Central:DataDirectory` | `data` (`/data` in the image) | Database (SQLite), blobs and cookie keys |
| `Central:Database:Provider` | `sqlite` | `sqlite` or `postgres` |
| `Central:Database:ConnectionString` | — | Required for `postgres` |
| `Central:Bootstrap:AdminEmail`, `Central:Bootstrap:AdminPassword` | — | First admin account |
| `Central:Bootstrap:Recover` | `false` | Make that account an enabled admin with that password at start (locked out) |
| `Central:MaxBlobMegabytes` | `200` | Largest file |
| `Central:Oidc:*` | off | Sign-in through an identity provider: `Enabled`, `Authority`, `ClientId`, `ClientSecret`, `RoleClaim`, `RoleMap`, … |
| `Central:TrustForwardedHeaders` | `false` (`true` in the image) | Behind a reverse proxy or on Azure |
| `Central:AllowInsecureHttp` | `false` | Only for a trusted test network |

`GET /healthz` answers without sign-in (for Docker and Azure health checks).

## Hosting

- **Docker:** `src/dotnet/Pfc.Central/Dockerfile` (multi-stage, runs as a non-root user, port 8080, volume `/data`),
  `deploy/central/docker-compose.yml` (SQLite) and `docker-compose.postgres.yml`.
- **Azure Web App:** `deploy/central/azure/main.bicep`: a Linux App Service plan, a Web App for Containers with
  WebSockets and session affinity on, HTTPS only, `/home` storage for blobs and keys, and Azure Database for
  PostgreSQL flexible server. `docs/central-server.md` has the steps. Nothing is deployed by this repository's
  pipelines; a church deploys to its own subscription.

## Acceptance (tested in CI)

- API: enrol, token auth and revocation, paging and cursor, tombstones, push with accept / unchanged / conflict /
  reject, blob upload with a wrong hash refused, size limits, roles.
- Sync end to end: an application library against a real in-process server: first sync, incremental sync, edits on
  both sides, conflict copy, server reset, Bible and media download, interrupted run repeated without duplicates.
- Web UI: sign-in, first-run setup, each management page renders and saves; a service can be built, marked ready
  and arrives in an application library.
- The same store tests run on SQLite and, in CI on Linux, on PostgreSQL. The container image is built and started
  in CI and must answer `/healthz`.
