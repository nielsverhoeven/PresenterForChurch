# Decisions by Niels

Recorded per session. Decision point codes (BP…) refer to an earlier draft plan (version 0.1, archived privately).

## 2026-11-03

| # | Decision | Choice | Consequence |
|---|---|---|---|
| — | Approach | Start from an existing open-source package instead of building from scratch (superseded 21-12-2026) | Superseded: PfC is built from scratch |
| — | Name | The product and this repository are called **Presenter for Church** (repository `PresenterForChurch`) | Working name for all .NET components |
| BP1 | Status of R9 (.NET) | **Hard requirement**, with nuance: C# is the main language, but Rust and C++ are allowed where efficiency and low latency demand it (see R0 and R9 in `requirements.md`). Only .NET plus Rust/C++ in the end product | A new build in .NET plus a native core becomes the goal; the earlier bridge plan was superseded on 21-12-2026 |
| BP2 | Strategy | **D+ direct**: new build in .NET (with native hot path), originally planned to start after a first Sunday on an existing open-source package (bridge superseded 21-12-2026). No full port (A), no strangler fig (C) | All build hours after the first Sunday go to the new build; the plan must tightly limit the scope (MVP) and include usable interim deliveries |
| BP3 | Capacity | **About 20 hours per week** (S20), one builder with AI agents | The impact analysis estimates D+ at 30–80 person-months AI-assisted; at about 64 net hours per month that is 3.5–9 years. Scope and order must absorb this |
| BP19 | Location of documents and code | **Separate private repo** `Presenter-for-Church` (superseded by D10, 21-12-2026) | The documents live in the root of this repo |
| — | Guiding principle | **Efficiency and low latency matter most** (new R0) | Technology choices (render, decode, NDI, IPC) are tested against this; native code is allowed for that purpose |

Not yet discussed: BP4–BP18, BP20. The draft plan will be rewritten on the basis of these decisions
(version 0.2) with its own target architecture note.

## 2026-11-03 (session 3: plan discussion plan v0.2)

Decision point codes BP21–BP40 refer to `analysis/target-architecture.md` §12, BP41–BP44 to
an earlier plan version (v0.2, archived privately) §6.4.

| # | Decision | Choice | Consequence |
|---|---|---|---|
| — | **Working model** | "This is a project that you and I undertake together. I tell you what has to happen, you build it, and afterwards I review it myself." Niels is client and reviewer; Claude builds with agents | Estimates of hours, money and calendar, stop rules and capacity questions are dropped from the plan. BP3 (20 h/week) counts as Niels' own time for steering and reviewing, not as build capacity. Plan v0.3 is a build order without hours |
| BP30 | Platform scope MVP | **Windows in production**; macOS (arm64) and Linux are built and smoke-tested; parity and macOS x64 after the MVP | The platform requirement from `requirements.md` is formally covered only after the MVP |
| BP31 | Goal of the new build | **O4: the complete .NET app** (the MVP). "18 months" is an ambition, not a hard milestone; the calendar follows what has been built and approved | No hard intermediate milestones O1/O2; but building blocks that Niels reviews one by one |
| BP37 | First delivery / reading of BP2 | **Directly the .NET app**, no Output Node alongside a bridge app | No `Pfc.Node` scaffolding and no coupling to the interim package's follower API (superseded 21-12-2026: no bridge phase) |
| BP41 | Timing of the spikes | After the first Sunday as a basis; **S1 earlier** if there is waiting time. Minimal S2 before A1 only with an AMD GPU in the production PC | Because the build capacity lies with Claude, S1 and S3 start directly after phase 0 |
| BP29 | Licence gateway, probe, NDI interop | **GPL-3.0-only with additional permission (§7)** for linking with the NDI and later DeckLink runtime; no third-party application code in those paths | Record per path in `REUSE.toml` before the first commit |
| BP42 | CCLI copyright line first Sunday | **Route via the interim package's agents** (superseded 21-12-2026); ask CCLI in week 1 whether a working arrangement suffices; own patch as fallback with an end date | Compliance blocks the first Sunday |
| BP13 | Bible translations | **NBV21, HSV, Statenvertaling (public domain) and English** | Apply for NBV21 and HSV licences independent of the application, for projection and streaming; second language is an MVP requirement (R8, R13) |
| BP20 | Second technician | No candidate yet; decide later | Not a precondition for the build |
| BP20 | Ownership of repos | **Niels' personal account**, second technician later as collaborator plus emergency access | No GitHub organisation now |
| BP43 | Money budget | **Not relevant** as a decision point (working model) | Purchases (test hardware, licences) come up as a concrete question when they are needed |
| BP32 | Hours budget and stop rule | **Not relevant** | Dropped |
| BP44 | Deviations register | **Not relevant** as a decision; what the MVP does not cover is listed as "later" in the build order | Dropped |

Still open (technical, addressed at the relevant build step): BP21–BP28 and BP33–BP36
(to be confirmed during the spikes), BP38 (PowerPoint, after the inventory of current usage), BP39 (signing),
BP40 (publication of the code), BP4–BP18 where still applicable.

## 2026-12-21 (sessions 5 and 6)

| # | Decision | Choice | Consequence |
|---|---|---|---|
| — | Basis of the product | **No existing open-source package is used as a basis.** PfC is a new software package, built from scratch: no fork, no bridge phase | Replaces the earlier approach decision of 03-11-2026 and the bridge in BP1, BP2, BP37 and plan v0.3 phase 1. Confirmed by Niels: the legacy system keeps running the services until PfC is stable |
| — | Language of the repository | **Everything in this repository is in English**: documents, file and folder names, commit messages | All documents translated and renamed (session 6); notes outside this repo stay in Dutch |

Design decisions of the same day (codes D1–D9, details in `design/README.md`):

| # | Decision | Choice | Consequence |
|---|---|---|---|
| D1 | Form of the design | **Product and UX design plus build specs per building block** in `design/` | Agents build against `design/specs/B01…B11`; the target architecture remains the rationale |
| D2 | NDI | **Hard MVP requirement** | `design/03-outputs-and-ndi.md`, spec B05 |
| D3 | Remote control | **Hard MVP requirement** for **iOS and Android** (next/previous slide) | Remote moves from "Later" into phase 3; R10 becomes MVP |
| D4 | Remote technology | **One .NET MAUI app** (`Pfc.Remote`) for iOS and Android, no web remote | Spec B10 |
| D5 | Main screen | **Usual slide-grid layout**: slide grid, click is live, preview optional | `design/02-operator-ui.md`, spec B08 |
| D6 | Stream source | **One NDI source with alpha** (UYVA); fill+key optional | Spec B05 |
| D7 | Remote MVP scope | **Browse plus service**: previous/next, live and next text, pick item, Blank/Logo, hardware buttons | Spec B10 |
| D8 | Basis | No existing package used as a basis (see above); the legacy system keeps running until PfC is stable | Bridge phase dropped |
| D9 | Licence | **Keep GPL-3.0-only**, with the additional permission for NDI linking (BP29), although no third-party application code is used | `REUSE.toml` per B01 |
| D10 | Repository | One public repository `PresenterForChurch` for documents and code; no separate `pfc` repo; earlier research and analyses archived privately; history restarted without references to the congregation or other products | Supersedes BP19, BP20 (account part) and BP40 |
| D11 | Version 0.1 | **Build a working version 0.1 autonomously** from the agreed design, in one go, and review it afterwards | `design/v0.1-scope.md` lists what it contains and the behaviour choices made on the way that still need Niels' review |
| D12 | Operator interface | **Renew the operator interface**, strongly inspired by the colour scheme, navigation and menu structure of a commercial reference, without rebuilding it | Plan in `design/07-ui-refresh.md`; built as packages UX0–UX8. The detailed choices in it are proposals for Niels' review |
| D13 | Donations | **A PayPal donation button** in the README and as the repository's Sponsor button | `.github/FUNDING.yml`; the same link as in Niels' other public repository. A donation buys no support, features or other licence |
| D14 | Logo | **"Window of slides"**: a church window in which every pane is a slide and the light panes form a cross; chosen by Niels from seven concepts | Masters in `design/brand/`; used for the Windows app, the installer and the remote app |

## 2026-12-21 (session 17)

| # | Decision | Choice | Consequence |
|---|---|---|---|
| D15 | Languages of the user interface | **English, Dutch, German and French** | Operator app, remote app and installer; every new string needs all four languages (checked by tests). The repository itself stays in English |
| D16 | Free Bibles | **Build a download of all freely available Bible translations** | `Pfc.Bibles` with a catalogue of public-domain and Creative Commons texts only, licence recorded per translation (`docs/bible-downloads.md`); licensed translations (BP13) still come from the publisher |

## 2026-12-21 (central server)

| # | Decision | Choice | Consequence |
|---|---|---|---|
| — | Central server | **Build a central web server** (.NET 10, Blazor, Docker and Azure Web App) where songs, Bibles, themes, media and services are managed for the whole church, with a sync to the application | `design/08-central-server.md`; projects `Pfc.Central`, `Pfc.Central.Contracts`, `Pfc.Sync` |
| — | Services on the server | The web pages get a design in which **the aspects of a service are managed** (order, songs, readings, look, media, people and notes, check) | Design 08, "Front-end design" |
| — | Accounts | **Accounts with roles and rights**; sign-in through an **identity provider with OpenID Connect**: a self-hosted provider now, Microsoft Entra ID later | Roles Viewer, Library editor, Service planner, Admin; generic OpenID Connect by configuration |

Choices made while building, for Niels to review (details and reasons in `design/08-central-server.md`): CS1 the
server is the source of truth and the application keeps a full local copy; CS3 SQLite by default and PostgreSQL as
an option (needed on Azure); CS5 one instance; CS6 on a conflict the server version wins and the local text is kept
as a copy; CS7 services are prepared on the server and pulled by the application, not sent up.

## 2026-12-22 (central server in use)

| # | Decision | Choice | Consequence |
|---|---|---|---|
| — | Look of the web pages | The central server carries **the logo and the styling of the suite** | Logo and icon from `design/brand/`, colours of the operator application's tokens |
| — | SongSelect import on the server | The **import of SongSelect downloads is also available in the web pages**, built as **shared code** with the desktop application wherever possible, to avoid duplicate code | `Pfc.Import.Songs` (reading the files, the rule for a song that exists already) is used by both; only storing and the screen differ |

## 2026-12-22 (theme editor)

| # | Decision | Choice | Consequence |
|---|---|---|---|
| D17 | Theme editor | **Movable blocks on a canvas with predictable components**, comparable to established commercial presentation software, and **separate kinds of themes** for Bible texts, songs and regular presentations | Replaces "form editor (no free-form editor)" in `design/02-operator-ui.md`; section "Theme editor" there |

Choices made while building, for Niels to review: a default theme per kind; `# ` and `## ` mark title and subtitle in text
slides; a theme from before keeps its look until its layout is changed; pictures in blocks stay on their computer; the
web pages show blocks but do not edit them. (The last two were replaced on 2026-12-29, D20.)
| — | SongSelect import with fewer steps | The import on the server must work **without going to another tab, downloading and uploading by hand**, inside the web pages where possible | An iframe is impossible (SongSelect forbids framing by other sites). Built instead: SongSelect in a window beside the page, a downloads folder that the page watches (Chromium browsers), paste from the clipboard and drop |

## 2026-12-22 (song lines per output)

| # | Decision | Choice | Consequence |
|---|---|---|---|
| D18 | How songs are stored and shown | A song is stored **as its lyrics are: one section per verse, chorus or bridge**. **Per output** it is set how many lines are shown at a time (for example 4 on the stage, 2 on the stream so that the camera picture has room). **The output with the fewest lines decides when to click** | `design/03-outputs-and-ndi.md`, "Song lines at a time"; settings on the Outputs page |

Choices made while building, for Niels to review: an output shows whole clicks only (3 next to 2 shows 2); the default is
"as the theme", so nothing changes until a number is chosen; a change applies from the next click; only songs, not Bible
readings and text items; the import keeps a labelled verse whole when the source has blank lines inside it.

## 2026-12-29 (language of the church)

| # | Decision | Choice | Consequence |
|---|---|---|---|
| D22 | Language per church | An administrator chooses only the **preferred language** of the church; it holds for the **web pages and the application**. **Every user can always choose another language** | `design/08-central-server.md`, "Language"; the web pages get English, Dutch, German and French, as the application has (D15) |

Choices made while building, for Niels to review: the application shows a changed language at its next start; a computer that
already had a language chosen keeps it; the sign-in page has a button per language.

## 2026-12-29 (profile photo)

| # | Decision | Choice | Consequence |
|---|---|---|---|
| — | Profile photo | **A user can set a profile photo** | In the web pages of the central server, the only part of the suite with user accounts; `docs/central-server.md`, "Profile photo" |

Choices made while building, for Niels to review: only the person and administrators see a photo; only the person changes
it; it is not taken from the identity provider.

## 2026-12-29 (adding media)

| # | Decision | Choice | Consequence |
|---|---|---|---|
| D19 | Adding media | **Drag and drop in the web pages and in the desktop application** | Web: the media page and the page of a service. Desktop: the items of a service, a service in the list, and the slides |

Choice made while building, for Niels to review: the desktop application keeps its own copy of every picture that is added
(also with the file dialog) in `media` next to the library; before, a service pointed to the original file.

## 2026-12-29 (theme editor in the web pages)

| # | Decision | Choice | Consequence |
|---|---|---|---|
| D20 | Theme editor in the web pages | **The editor with movable blocks must be in the web pages of the central server too** | One shared `ThemeDraft` behind both editors; `design/08-central-server.md`, "Making a theme" |

Choices made while building, for Niels to review: pictures in blocks now go along with the sync, because a theme made in
the web pages has no other way to show them on a computer; a new theme starts from a template, as in the application.

## 2026-12-29 (Bible download on the central server)

| # | Decision | Choice | Consequence |
|---|---|---|---|
| D21 | Downloading Bibles | **The download of Bibles from the internet is available in the web pages as well as in the application** | Page `/bibles/download` on the central server; catalogue, download and conversion are shared code (`Pfc.Bibles.Catalog`) |

Choices made while building, for Niels to review: next to the built-in list there is the live list of eBible.org, under the
same licence rule (public domain, CC BY, CC BY-SA); three texts that are public domain in the United States but not in the
European Union are left out; for the others the page gives a warning.

## 2026-12-29 (AI tools)

| # | Decision | Choice | Consequence |
|---|---|---|---|
| — | Operating the desktop application with AI tools | The desktop application gets a **good integration with AI tools such as Claude**, so that it is easy to operate with them | An MCP server in the desktop application, `docs/ai-tools.md`; settings page *AI tools* |

Choices made while building, for Niels to review: everything is off until the operator switches it on; changing what is on the
screens is a second switch; without it a tool also leaves the open service alone while something is on the screens; no tool deletes
songs or services; the connection is local to the computer and the user (a named pipe, no network port).

## 2026-12-29 (API and MCP server)

| # | Decision | Choice | Consequence |
|---|---|---|---|
| D23 | API and MCP server | **The web app gets an API, and an MCP server for it that anyone can host** | `docs/api.md`, `docs/mcp-server.md`; CS8 and CS9 in `design/08-central-server.md` |

Choices made while building, for Niels to review: a personal key per program with the rights of its owner; every role can
make keys; a key lasts a year unless chosen otherwise; no accounts, devices or activity log through the API; the assistant cannot
upload files or edit themes, and cannot delete a song that a service uses. A key keeps working after a change of password and
after its owner is removed at the identity provider; disabling the account stops it.

## 2026-12-29 (three outputs, each on a screen or over NDI)

| # | Decision | Choice | Consequence |
|---|---|---|---|
| D24 | Outputs | **There are three outputs: Audience, Stream and Stage. Each can go to a local screen (such as HDMI) or over NDI** | The tool bar shows the three outputs instead of "Audience" and "NDI"; `design/03-outputs-and-ndi.md` |

Choices made while building, for Niels to review: an output can also go both ways at the same time; every screen is off until a
monitor is chosen for it and NDI stays on by default, so nothing changes for an existing installation; a monitor shows one output; the
stream on a screen is text on black.

## 2026-12-30 (WinGet)

| # | Decision | Choice | Consequence |
|---|---|---|---|
| D25 | WinGet | **Prepare what is needed for WinGet releases** | `docs/winget.md`, `installer/winget`, `winget.yml`; nothing goes to Microsoft before Niels switches it on |

Choices made while building, for Niels to review: the package is called `PresenterForChurch.PresenterForChurch`; only stable versions;
installation for all users only; NDI is mentioned but not installed.

## 2026-12-30 (code signing)

| Code | Subject | Decision | Consequence |
|---|---|---|---|
| D26 | Signing the Windows files | **Apply to the SignPath Foundation** (free for open source); Windows then shows *SignPath Foundation* as the publisher | `docs/code-signing-policy.md` and `docs/privacy.md`; until the project is accepted the files stay unsigned |
