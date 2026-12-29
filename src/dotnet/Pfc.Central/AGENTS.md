<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Central — the central server

Purpose: `pfc-central`, the shared library of a church: web UI (Blazor, interactive server) and sync API v1 in one process
(design `design/08-central-server.md`; wire types in `Pfc.Central.Contracts`).

| Folder | Contents |
|---|---|
| `Persistence/` | `CentralDbContext` (SQLite or PostgreSQL), entities, schema creation and how upgrades are added |
| `Services/` | What pages and the API call: `LibraryStore`, `BlobStore`, `BibleFileReader`, `UserService`, `DeviceService`, `AuditLog` |
| `Auth/` | Cookie sign-in of people (password or OpenID Connect), bearer tokens of devices, roles and policies |
| `Api/`, `Web/` | Sync endpoints; the library API v1 (`LibraryEndpoints`, `docs/api.md`); sign-in, sign-out, setup and own-password posts, security middleware |
| `Resources/` | Texts of the pages in four languages: one `<Area>.resx` + `.nl`, `.de`, `.fr` per area |
| `Components/` | Blazor shell. `/login`, `/setup`, `/account` and `/settings` are static forms (`[ExcludeFromInteractiveRouting]`) |

Invariants
- **Single writer.** Every write to the database or the blob folder holds `WriteGate` (not re-entrant). One instance only.
- **Revision.** Items are written only through `LibraryStore`, which raises the counter in the same transaction. The change feed
  stays gap-free only that way. A page of changes ends at `limit` items or 8 MB of payload, whichever comes first.
- **Canonical payloads.** Stored JSON and content hash come from the typed record and `CentralJson`.
- **Hashes only** for device tokens, enrolment codes and the setup code. Logs and the audit trail hold no tokens, codes
  (except the one-time setup code at first start), passwords or lyrics.
- **No `HttpContext` in services.** The actor is passed in (e-mail address of a person, `device:<name>` for a device).
- Services do not check roles: every page and endpoint states its policy, and every action of an interactive page that changes
  something must be behind `LibraryWrite`, `ServicesWrite` or one of the `Manage…` policies. `/api-keys` is for
  everyone (`LibraryRead`): `ApiKeyService` lets people touch only their own keys, administrators all.
- **Library API** (`/api/v1`): only API keys open it (scheme `ApiKey`, policies `Policies.ForApiKey(right)`), never the cookie or a
  device token. Roles are read anew at every request. Every write goes through the same `LibraryStore` as the pages and needs
  `If-Match`. A change of a call or field is a change of a public contract: only add. `Pfc.Central.Mcp` is a client of it.
- Times come from the injected `TimeProvider`.
- The CSP allows no inline script: no `<ImportMap />`, no inline `<script>`.
- Search folding has its own table: `string.Normalize` does nothing under invariant globalization.

Accounts
- An account has any set of `Viewer`, `LibraryEditor`, `ServicePlanner`, `Admin`; `Auth/RolePermissions` is the only table of
  rights. No role: the person can sign in and sees only `/no-access`. The last enabled `Admin` cannot be removed, disabled,
  demoted, or lose the role through a sync from the identity provider; with a provider the same holds for the last one with a
  password. Until there is one, `/setup` works. `Central:Bootstrap:Recover` brings the bootstrap admin back.
- No lock-out: after 5 failures an address (known or not) is looked at once per 1 to 30 seconds (`UserService`).
- A sign-in has an id and an absolute end as claims (`CentralClaims`, `Auth/SessionRegistry`): 24 h for passwords (cookie:
  12 h idle), 12 h through the provider; sign-out revokes the id, so open circuits end at their next check.
- A schema change adds a step in `Persistence/DatabaseInitializer` (now version 5).
- `Central:Oidc` (`OidcOptions` in `CentralOptions.cs`) is any OpenID Connect provider; nothing is vendor specific.
  `Auth/OidcSetup` is the handler, `Auth/ExternalSignIn` turns claims into an account. The cookie principal is the same as
  for passwords. Only the ID token is kept (in the cookie), as `id_token_hint` for sign-out.
- `AllowLocalSignIn=false` with `BreakGlassLocalAdmin=true`: administrators still sign in with a password at `/login?local=1`.
- `form-action 'self'` also covers redirects after a form post: going to the provider is a link, or a page that navigates.

Texts and language
- Rule (of the library and service pages only those for themes follow it yet): no text for people in a `.razor` file or a refusal: every page has `T` (`UiText`, from `_Imports.razor`), `T["Area.Key", args]`;
  `T.Count("Area.Key", n)` picks `.One` or `.Many`. A new area is named in `UiStrings.Areas`. Tests check that all four
  languages have the same keys and placeholders. There is no `CultureInfo` here (invariant globalization).
- A refusal is `CentralException.Refused(code, "Errors.Key", args)`: `Message` stays English for the log and the API, pages show `T.Of(ex)`.
- Which language: own choice of the account (or the cookie before signing in), else the church's (`LanguageService`), else English.
  `LanguageMiddleware` sets it per request; `App.razor` hands it to the circuit. A change is a form post with a full page load.

Run from source: `dotnet run --project src/dotnet/Pfc.Central` (Development allows plain HTTP; data in `data/` here). The first start
writes the setup code to the console.

Test: `dotnet test src/dotnet/tests/Pfc.Central.Tests`. To run the store and API tests on PostgreSQL as well:
`docker run -d --rm -e POSTGRES_PASSWORD=test -p 54329:5432 postgres:17-alpine`, then set
`PFC_CENTRAL_TEST_POSTGRES='Host=127.0.0.1;Port=54329;Username=postgres;Password=test'`. Each test makes and drops its own database.
End to end in a browser: `tests/central-e2e/run-local.sh` (Playwright); it finds controls by role, label and text, so keep it in step when those change.

## Pages
- `Components/Pages/Library/` (songs, Bibles, themes, media, devices, activity) with plain, tested models in `Editing/`; `Components/Pages/Services/` + `Components/Services/` (the service editor) with its logic in `Services/ServiceEditing/` and `Services/ServiceChecker.cs`. Keep logic out of the `.razor` files.
- Theme editor (`/themes/new`, `/themes/{id}`): `Components/Themes/` is a thin view of `Pfc.Domain.ThemeEditing.ThemeDraft`, shared with the desktop application; `Editing/ThemeEditModel.cs` adds the picture ids and what stops saving. `wwwroot/js/themes.js` draws a drag and sends the result when it ends. `wwwroot/js/theme-geometry.js` repeats `BlockGeometry.cs`: change both, `tests/theme-geometry-cases.json` checks them against each other. Styles are only made in `ThemePreviewStyle.cs`, every value through `CssGuard`; texts are in `Resources/Themes*.resx`, with the names of kinds, blocks and templates through `Editing/ThemeTexts.cs` (`T.Kind(...)`).
- `/songs/import` (`SongSelectImport.razor`, `Services/SongSelectImportService.cs`): reading the download and the merge rule come from `Pfc.Import.Songs`, shared with the desktop application; only finding the song by CCLI song number and storing it are here. The server never contacts SongSelect. `wwwroot/js/songselect.js` (the CSP allows `'self'` only) opens SongSelect in a window beside the page, watches a folder the user picks (File System Access, Chromium only) and reads the clipboard; a watched file reaches the page through `ReceiveDownloadAsync` in one connection message, hence the 24 KB limit. SongSelect cannot be shown in an iframe (its framing headers).
- Uploading media: `Components/Shared/FileDrop.razor` + `wwwroot/js/filedrop.js` is the one file field that takes dropped files (`WholePage`: anywhere in `<main>`); it hands them to the `InputFile` inside it and checks nothing, so the page checks rights and types. `Services/MediaUploadService.cs` turns a file into a media item, for the media page and for `Components/Services/MediaDrop.razor` in the service editor.
- `/bibles/download` (`BibleDownload.razor`, `Services/BibleDownloadService.cs`): catalogue, download, checks and conversion come from `Pfc.Bibles.Catalog`, shared with the desktop application; only storing the result as a Zefania blob is here. The only outgoing connection of the server besides the identity provider.
- The look follows the suite: logo and icons in `wwwroot/brand/` are copies of `design/brand/`, the colours in `wwwroot/app.css` follow `Pfc.Desktop/Styles/Tokens.axaml`.
- `GET /files/{hash}` (`Web/BlobEndpoints.cs`) serves files to signed-in people; only an allow-list of types is shown inline, everything else is a download.
- Profile photos: `wwwroot/js/photo.js` (custom element `pfc-photo` on `/account`) cuts a 256 x 256 JPEG that fits in the 64 KB limit of the account forms; `UserService` accepts nothing else. `Avatar.razor` shows a person everywhere.
- The Content-Security-Policy allows no inline scripts and no external resources: no CDN, no script libraries.
- `pfc-central --healthcheck` asks the running server for `/healthz` (the container health check).
