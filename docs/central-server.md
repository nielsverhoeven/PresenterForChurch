<!-- SPDX-License-Identifier: GPL-3.0-only -->
# PfC Central: the central library server

PfC Central is a small web server where a church keeps its shared songs, Bibles, themes and media, and prepares
its services. People use it in a browser; every computer that runs Presenter for Church pulls the library in and
keeps working without the network. The design is in [`design/08-central-server.md`](../design/08-central-server.md).

Version 0.1 of the server: web pages in four languages, one church per server, one instance.

## What you need

- A machine that runs containers (a home server, a NAS, a small cloud machine) or an Azure subscription.
- A name for the server and **HTTPS**. The application refuses to sync over plain HTTP (except with `localhost`),
  so put a reverse proxy with a certificate in front (for example Caddy, Traefik or nginx; on Azure the platform
  does it). The proxy must pass WebSockets and the headers `X-Forwarded-Proto`, `X-Forwarded-Host` and
  `X-Forwarded-For`. Give it room for large response headers too: after a sign-in through an identity provider the
  server sets cookies that do not fit in the default buffer of nginx, which then answers 502 ("upstream sent too big
  header") on `/signin-oidc`. For nginx: `proxy_buffer_size 32k;` in the location of this site.
- Do **not** publish port 8080 to the internet next to the proxy: the server trusts the forwarded headers of
  whoever reaches it.

## Run it with Docker

Every release publishes the server as a ready-made image, `ghcr.io/nielsverhoeven/pfc-central` (Linux, x64), so nothing
has to be built. Download [`docker-compose.yml`](../deploy/central/docker-compose.yml) and start it:

```
PFC_ADMIN_EMAIL=you@example.org PFC_ADMIN_PASSWORD='a long password' \
  docker compose -f docker-compose.yml up -d
```

That downloads the image, keeps all data in the volume `central-data`
(mounted at `/data`: the SQLite database, the files and the cookie keys) and listens on `127.0.0.1:8080`.
Point the reverse proxy at that port. `docker-compose.postgres.yml` is the same with PostgreSQL.

Without the two admin variables the server writes a one-time setup code to its log (`docker logs <container>`)
and asks for it at `/setup`.

Without compose:

```
docker run -d --name pfc-central --restart unless-stopped -p 127.0.0.1:8080:8080 -v /srv/pfc-central:/data \
  ghcr.io/nielsverhoeven/pfc-central:nightly
```

| Tag | Image |
|---|---|
| `nightly` | The newest change on `main`; what the compose files use |
| `<version>`, for example `0.1.0-nightly.58` | Exactly that release. The newest 10 nightlies are kept, stable versions stay |
| `latest` | The newest stable release (there is none yet) |

`PFC_CENTRAL_IMAGE=<image>` makes the compose files use another image than `nightly`.

**Update:** back up first (below), then `docker compose -f docker-compose.yml pull` and the `up -d` command again. A newer
version may upgrade the database, which an older version then refuses.

**A server without internet:** download `pfc-central-<version>-docker-x64.tar.gz` from the
[Releases page](https://github.com/nielsverhoeven/PresenterForChurch/releases) and load it with `docker load -i <file>`.
Then name that version, because `nightly` is not on that machine: `PFC_CENTRAL_IMAGE=ghcr.io/nielsverhoeven/pfc-central:<version>`.

**Build it yourself** (also for another processor, such as ARM), from a clone of this repository:

```
docker build -f src/dotnet/Pfc.Central/Dockerfile -t pfc-central src/dotnet
PFC_CENTRAL_IMAGE=pfc-central docker compose -f deploy/central/docker-compose.yml up -d
```

The container runs as a non-root user (uid 1654). A folder of the host that is mounted at `/data` must be writable
by the user the container runs as; either give the folder to that uid or start the container as the owner of the
folder (`--user <uid>:<gid>`).

**Back up** the `/data` folder (and the PostgreSQL database when you use it). With SQLite, stop the container or
use `sqlite3 central.db ".backup ..."` for a consistent copy.

## Settings

Environment variables (two underscores between the parts):

| Variable | Default | Meaning |
|---|---|---|
| `Central__ServerName` | `Presenter for Church Central` | Shown in the pages and in the application |
| `Central__DataDirectory` | `/data` in the image | Database (SQLite), files, cookie keys |
| `Central__Database__Provider` | `sqlite` | `sqlite` or `postgres` |
| `Central__Database__ConnectionString` | | For `postgres`, e.g. `Host=db;Database=pfc_central;Username=pfc;Password=...` |
| `Central__Bootstrap__AdminEmail`, `Central__Bootstrap__AdminPassword` | | The first administrator; used only while there is none. Password at least 12 characters |
| `Central__Bootstrap__Recover` | `false` | Locked out: make the account above an enabled administrator with that password at start. Remove it afterwards |
| `Central__MaxBlobMegabytes` | `200` | Largest media or Bible file |
| `Central__TrustForwardedHeaders` | `true` in the image | Believe the reverse proxy about HTTPS and the host name |
| `Central__AllowInsecureHttp` | `false` | Allow plain HTTP. Only for a test on a trusted network |
| `Central__Oidc__...` | off | Sign-in through an identity provider, see below |

`GET /healthz` answers without sign-in; the image has a health check that uses it.

## Accounts, roles and rights

| Right | Viewer | Library editor | Service planner | Admin |
|---|---|---|---|---|
| Read the library and the services | yes | yes | yes | yes |
| Change songs, Bibles, themes, media | | yes | | yes |
| Create and change services | | | yes | yes |
| Devices, accounts, activity, settings | | | | yes |

An account can have several roles. Admins manage accounts under **Users**; everyone changes their own password
under **My account**. An account without a role sees only a page that says so. The last admin cannot be removed, and
with an identity provider switched on neither can the last admin with a password.

**Profile photo.** Under **My account** everyone can choose a photo, move and enlarge it in a circle, and save or remove
it. It shows next to the own name in the menu and, for admins, on the Users page; without a photo the initials show. The
browser cuts the photo to a small square (256 x 256) before sending it, so the original and the place and time a phone
stores in it stay on the device. Photos are in the database, so a copy of the database has them too. The first start of this version
upgrades the database; an older version of the server then refuses it, so make a backup first.

After 5 wrong passwords in a row an address has to wait between attempts, from 1 up to 30 seconds ("Too many attempts;
try again in a moment"). Accounts are never locked. A sign-in lasts at most 24 hours (12 through the identity provider,
and 12 without use).

**Locked out.** When no administrator can sign in (password forgotten, the provider gone), add
`Central__Bootstrap__Recover=true` to the environment next to `Central__Bootstrap__AdminEmail` and
`Central__Bootstrap__AdminPassword` (at least 12 characters) and restart. The server creates that account, or enables
it, gives it the `Admin` role and that password. Sign in (with local sign-in switched off: at `/login?local=1`, which
needs `BreakGlassLocalAdmin`), then remove `Recover` and restart: as long as it is set, every start sets the password again.

### Language

Under **Settings** an admin chooses the preferred language of the church: English, Dutch, German or French. Everyone sees
the pages in that language until they choose their own under **My account** (or, before signing in, with the buttons on the
sign-in page). Connected computers use it after their next sync and a restart of the application, unless a language was
chosen in the settings of the application itself. Choose "Preferred language of the church" there to follow the server again.

### Sign-in through an identity provider (OpenID Connect)

Any provider that follows OpenID Connect works by configuration. Register the server there as a confidential web
client with redirect address `https://<your server>/signin-oidc` and sign-out address
`https://<your server>/signout-callback-oidc`, then set:

| Variable | Default | Meaning |
|---|---|---|
| `Central__Oidc__Enabled` | `false` | Switch it on |
| `Central__Oidc__DisplayName` | `Single sign-on` | Text of the button on the sign-in page |
| `Central__Oidc__Authority` | | Issuer address of the provider |
| `Central__Oidc__ClientId`, `Central__Oidc__ClientSecret` | | From the provider |
| `Central__Oidc__Scopes` | `openid profile email` | |
| `Central__Oidc__RoleClaim` | `groups` | The claim that carries groups or roles |
| `Central__Oidc__RoleMap__<value>` | | Role(s) for a value of that claim: `Viewer`, `LibraryEditor`, `ServicePlanner`, `Admin` (several separated by commas) |
| `Central__Oidc__DefaultRoles__0`, `__1`, … | none | Roles for someone no mapping applies to. None = no access until an admin gives a role |
| `Central__Oidc__SyncRolesOnSignIn` | on when there is a role map | Replace the roles at every sign-in by the mapped ones |
| `Central__Oidc__AllowLocalSignIn` | `true` | Show the e-mail and password form too |
| `Central__Oidc__BreakGlassLocalAdmin` | `true` | With local sign-in off, admins can still use a password at `/login?local=1` when the provider is down |
| `Central__Oidc__RequireVerifiedEmail` | `true` | Refuse a sign-in whose `email_verified` claim is false, and only link to an existing account on a verified address |

How an account is found: by provider and subject; else an existing account with the same **verified** e-mail
address is linked; else a new account is made. Nobody becomes admin by being first: the first admin through the
provider needs a mapping to `Admin` (or use the bootstrap admin and give roles by hand).

**authentik** (self-hosted). Create an *OAuth2/OpenID Provider* (confidential client, with a signing key selected)
and an application for it; the authority is `https://<authentik host>/application/o/<application slug>/`. The
`groups` claim comes with the `profile` scope. Recent versions send `email_verified: false` by default: change the
e-mail scope mapping there so that it states the address as verified when your addresses are, or set
`RequireVerifiedEmail=false` if every account in that provider is yours to trust.

```
Central__Oidc__Enabled=true
Central__Oidc__DisplayName=Church account
Central__Oidc__Authority=https://auth.example.org/application/o/pfc-central/
Central__Oidc__ClientId=<client id>
Central__Oidc__ClientSecret=<client secret>
Central__Oidc__RoleMap__pfc-admins=Admin
Central__Oidc__RoleMap__pfc-library=LibraryEditor
Central__Oidc__RoleMap__pfc-planners=ServicePlanner
Central__Oidc__RoleMap__pfc-viewers=Viewer
```

**Microsoft Entra ID.** Register an application (web platform) with both addresses above, give it a client secret,
define app roles (for example `PfcAdmin`, `PfcLibrary`, `PfcPlanner`) and assign people or groups to them. The
authority is `https://login.microsoftonline.com/<tenant id>/v2.0`, the role claim is `roles`:

```
Central__Oidc__Enabled=true
Central__Oidc__DisplayName=Microsoft account
Central__Oidc__Authority=https://login.microsoftonline.com/<tenant id>/v2.0
Central__Oidc__ClientId=<application id>
Central__Oidc__ClientSecret=<client secret>
Central__Oidc__RoleClaim=roles
Central__Oidc__RoleMap__PfcAdmin=Admin
Central__Oidc__RoleMap__PfcLibrary=LibraryEditor
Central__Oidc__RoleMap__PfcPlanner=ServicePlanner
```

Entra ID sends no `email_verified` claim. With the default settings an account that already exists with the same
address (the bootstrap admin, for example) is therefore not linked and that sign-in is refused; set
`RequireVerifiedEmail=false` for a single tenant whose addresses you control, or remove the old account first.
This sign-in was tested against a standards test provider and works with a real authentik (behind nginx, with
the larger buffer named above); it was not yet tried against Entra ID.

## Import songs from SongSelect

On the Songs page, **Import from SongSelect** brings in the lyrics that a signed-in SongSelect user downloads: a lyrics
text file, a `.usr` file or a ChordPro file.

1. **Open SongSelect beside this page.** SongSelect forbids being shown inside another site (its own framing rules), so
   it opens in a window of its own next to the import page. Sign in there with your own account.
2. **Choose the folder for SongSelect downloads** (Chrome and Edge). Browsers do not let a page read the Downloads
   folder itself, so make a folder inside it (for example `SongSelect`), choose it once on the page and save the
   downloads there (as the browser's download location, or by letting the browser ask where to save). While the page
   stays open, every lyrics download with a CCLI song number that lands in the folder is picked up by itself. A new
   song goes into the library at once (you can switch that off); a song that is there already waits in the list for
   your check.
3. In other browsers, or if you prefer: drop the downloaded file on the page, or copy the lyrics in SongSelect and use
   **Paste the copied lyrics from the clipboard**.

A song whose CCLI song number is already in the library gets the new text and credits; it keeps its place in services,
its songbook, its language and the arrangements that still fit. The server itself never contacts SongSelect: the page
only reads files in the folder you picked and text you copied, in your own browser. Using the downloads is subject to
your own SongSelect terms and licence. The desktop application reads the same files with the same code.

## Add media

On the page **Media**, drop files from your computer anywhere on the page, or choose them. In a service, do the
same (the box is on the tabs **Order** and **Media**; for people who may change both the library and services): the files go to
the media library and to the end of the order. Stay on the page until every file is listed as added. At most 100 files at a
time; folders are refused. The application shows only PNG, JPG and WebP pictures; the **Check** tab names other files in a
service.

## Download free Bibles

On the Bibles page, **Download free Bibles** shows the same two lists as the application, the built-in one and the much larger
one of eBible.org: translations in the public
domain or under a free Creative Commons licence ([the list](bible-downloads.md)). Tick what the church uses and press
**Download**. The server fetches each file itself, checks it and puts the translation
in the library with its licence note; the computers get it at their next synchronisation. Keep the page open while it
downloads: leaving it stops the rest, and what was added stays. A translation id that is in the library already is never
overwritten.

The server needs to reach `raw.githubusercontent.com` (built-in list) and `ebible.org` over HTTPS for this. The usual `HTTPS_PROXY` variable is honoured.
Without that access everything else keeps working, and the page says that the server has no connection.

## Connect the application

1. In the web pages: **Devices → Enrol a device**, choose whether that computer may send its own songs and themes,
   and note the code (valid 15 minutes, single use).
2. In Presenter for Church: **Settings → Central library**: the server address (`https://...`) and the code, then
   *Connect* and *Sync now*.

What sync does: songs, themes, Bibles and media come in; services marked **Ready** on the server become services in
the application. A song or theme that is on the computer already with exactly the same content is matched with the
server's, not added a second time. When a song was changed on both sides, the server's text wins and the local text is
kept as "*title* (local copy)"; "(local copy)" items stay on the computer until you change them. Removing something for
everybody is done in the web pages. With "Send my changes to the server" on (and a device that may write), local songs
and themes are sent up; it is off again after every *Connect*. Computers that have the same imported library do not
double it on the server, as long as each has synchronised the server's copy before its songs are edited.

Themes with movable blocks need a server of the same version or later: an older server drops the blocks of a theme that
is sent to it, and a computer with an older version does not show them. **Update the server first, then every computer,
and only then make themes with blocks.** The server refuses a change of such a theme from an older version, so that the
layout is not lost; that computer gets the blocks once it is updated.

### Themes in the web pages

**Themes → New theme** offers layouts for songs, Bible texts and presentations. The editor works like the one in the
application: drag a block to move it, drag a handle to resize it, and change the rest on the pages *Block* and *Theme*
beside the slide; [Getting started](getting-started.md) lists the keys. On a phone, tap a block first and then drag it.
Pictures, for the background and in a block, come from **Media**. A picture that was chosen in the application goes to
Media with the theme. Nothing is stored until **Save**; the computers get the theme at their next sync.

Media files arrive in the folder `central-media` next to the library file.

## Other programs and AI assistants

Under **API keys** everyone can make a key with which another program works with the library in their name, never with
more rights than their roles. [`api.md`](api.md) describes the API; [`mcp-server.md`](mcp-server.md) is about the MCP server
that lets AI assistants use it, which you can run yourself. The first start of a version with a new database upgrades the
database, and older versions then refuse it: make a backup first.

When someone leaves, disable their account under **Users** (or revoke their keys): a key keeps working when its owner only changes
their password or is only removed at the identity provider.

## Azure Web App

`deploy/central/azure/main.bicep` creates a Linux App Service plan, a Web App for Containers (HTTPS only,
WebSockets and session affinity on, health check, one instance) and Azure Database for PostgreSQL flexible server.
The database is PostgreSQL there because the persistent `/home` share of App Service cannot hold a SQLite database
(it cannot lock the file); files and cookie keys do live on `/home`.

```
az group create -n pfc-central -l westeurope
az deployment group create -g pfc-central -f deploy/central/azure/main.bicep \
  -p name=<short-name> image=ghcr.io/nielsverhoeven/pfc-central:<version> \
     adminEmail=you@example.org adminPassword='<long password>' databasePassword='<another one>'
```

An image you built yourself has to be in a registry the web app can pull from; give `registryUrl`, `registryUsername`
and `registryPassword` when that is private. Identity
provider settings go in `extraSettings` (a secure parameter). The database accepts connections from inside Azure
only and is protected by its password; use a virtual network when you need more. Do not scale out to more than one instance. This template was validated
with the Bicep compiler; it has not been deployed by this project.

## End-to-end tests

`tests/central-e2e` drives the web pages and the sync API in a real browser (Playwright, Node 22) and leaves a report
and numbered screenshots. Its [`README.md`](../tests/central-e2e/README.md) has the details.

Against a server built from the source tree (empty temporary data, stopped afterwards):

```
cd tests/central-e2e
npm ci && npx playwright install chromium
./run-local.sh
```

Against a deployed server:

```
PFC_E2E_BASE_URL=https://central.example.org PFC_E2E_ADMIN_EMAIL=you@example.org PFC_E2E_ADMIN_PASSWORD='...' \
  npx playwright test
```

The account is a local administrator of that server. Optional, to sign in through the identity provider as well:
`PFC_E2E_SSO_USER`, `PFC_E2E_SSO_PASSWORD`, `PFC_E2E_SSO_KIND=authentik`. `PFC_E2E_EVIDENCE_DIR` sets where the
screenshots go (`evidence/`).

Everything the suite makes starts with `E2E <run id>` (accounts: `e2e-<run id>-...@e2e.example.org`) and is removed at
the end, also after failures; it changes and deletes nothing else. Devices cannot be deleted, so the test device stays
in the list as revoked, and the actions stay in the activity log. The report of a failed test holds traces with
passwords and session cookies: do not pass it on.

## Licences

Song texts and Bible translations are usually under licence. The server gives them only to signed-in people and
enrolled computers; it has no public pages. The church remains responsible for its licences.
