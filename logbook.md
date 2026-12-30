
## 2026-11-03 (session 3, continued)

- Target architecture v1.1 and plan v0.2 delivered and verified.
- Plan discussion with Niels: BP30, BP31, BP37, BP41, BP29, BP42, BP13, BP20 decided; BP32, BP43,
  BP44 dropped. Working model recorded: Niels decides, Claude builds with agents, Niels reviews.
- Wrote `plan/plan-v0.3.md`: build order without hours, money or calendar. v0.2 is obsolete.
- Next: phase 0 (repo `pfc`, `Pfc.Import`, `Pfc.Probe`, spikes S1/S3).

## 2026-11-04 (session 4: development environment and handover to another device)

- Question from Niels: develop on a home server (Docker, otherwise VM). Trade-off recorded in
  `analysis/development-environment.md`; still open, server facts missing. Niels continues on another
  laptop for now.
- `CLAUDE.md` (project instructions for Claude in this repo) and `START-HERE.md` (starting on another
  device) added; `README.md` updated.
- Notes outside this repo updated (work item, analysis notes, working method, logbook, knowledge-base note).
- No code, no changes to equipment.

## 2026-12-21 (session 5: analysis of established commercial presentation software from public sources)

- Request from Niels (point 3): analyse the leading commercial presentation software thoroughly. Not downloaded or decompiled (rule 3, BP29);
  public sources instead (release notes, documentation, reviews).
- Report written (archived privately), with adversarial review (opus) incorporated.
- Correction from Niels: the remote control app is for **iOS and Android** (not macOS).
- Aligned with the design decisions of the same day (MAUI remote in the MVP, no existing package as basis, directly live). Open:
  whether or not to have a third-party-compatible API subset for Companion/Stream Deck (advice: option after the MVP).
- Notes outside this repo not yet updated.

## 2026-12-21 (session 6: repository in English, README updated)

- Request from Niels: the README still said that PfC is based on a fork of an existing package, which is wrong; update
  it and make everything in the repository English.
- `README.md` and `CLAUDE.md` rewritten: PfC is a new package built from scratch, everything in
  English (also commit messages).
- All documents translated from Dutch to English by parallel agents (sonnet), with structure checks per file
  (headings, table rows, code fences). Files and folders renamed: `analyse/` → `analysis/`, `eisen.md` →
  `requirements.md`, `besluiten.md` → `decisions.md`, `logboek.md` → `logbook.md`, `START-HIER.md` →
  `START-HERE.md`, `doelarchitectuur.md` → `target-architecture.md`, and others.
- Number formats converted to English; inline markers are now `[inference]`, `[unknown]`, `[dk]` (domain knowledge).
- Historical documents translated as written; `plan-v0.3.md` and `requirements.md` got a note that the
  bridge plan is superseded. Decisions of 21-12-2026 added to `decisions.md`.
- Notes outside this repo not updated (they stay Dutch; links to renamed repo files may need updating).

## 2026-12-21 (session 7: reference implementation review)

- Request from Niels (item 1): analyse an existing open-source reference implementation for quality and design, make it build, and
  recommend performance improvements, where rebuilding parts in another language is allowed.
- Finding: there is no PfC code yet (no code repository created). The reference implementation is only a source of ideas,
  since it is no longer a basis.
- The reference implementation builds (all modules) and its NDI, output, show and server test suites pass on
  Linux. No code change needed.
- Render benchmark on a 4-core x86 VM: one off-screen frame ~19 ms at 1080p, ~60–77 ms at 4K (p99),
  readback the largest part.
- Written an analysis (archived privately): findings Q1–Q12, the NDI frame path, what PfC
  builds natively, five points for the design, the iOS/Android remote. Notable: the reference implementation's
  next/previous-slide commands only advance decks, not songs or Bible verses. Reviewed adversarially
  (opus agent) and corrected.
- Not done: notes outside this repo.

## 2026-12-21 (session 8: repository cleanup)

- Decision D10: one public repository `PresenterForChurch` holds both documents and code; there is no separate
  `pfc` repository. Earlier research and analyses are archived privately.
- The repository history was restarted, and the documents were reworded to remove references to the first
  congregation and to other presentation products. Technical content, requirement codes (R0–R13), decision codes and
  the build order are unchanged.
- Terminology aligned: the per-output layer visibility profile is now called an *output profile*; the layer names
  are Background colour, Video input, Media, Slide, Announcement, Overlay, Message, Mask.

## 2026-12-21 (session 9: spike S1, NDI output with alpha)

- Request from Niels: start building with the NDI spike (S1, spec B05), the largest technical risk.
- Built: `schema/shm/v1.md` (engine → gateway frame ring), Rust workspace `src/native` (`pfc-core`: rational
  frame grid, deadline pacer, CPU reference RGBA → UYVY/UYVA; `pfc-shm`: the ring; `pfc-engine test-pattern`),
  .NET solution `src/dotnet` (`Pfc.Interop.Shm`, `Pfc.Interop.Ndi`, NativeAOT `Pfc.NdiGateway`, tests), run notes
  and scripts in `tools/ndi-spike`, CI workflow, `REUSE.toml` and `LICENSES/` (GPL-3.0-only, NDI exception).
- Conventions chosen: BT.709 limited range, straight full-range alpha with alpha-weighted chroma (V-NDI-4,
  still to confirm in a receiver); timecodes on the rational UTC grid; `clock_video = false`.
- Verified in the cloud (no NDI runtime there): 31 Rust and 16 .NET tests, a cross-language ring test, a
  two-thread stress test of the ring protocol (it found a slot-reuse race, fixed by putting the two reader slots in
  one atomic word), NativeAOT publish without warnings, and an end-to-end run with an engine restart: 0 drops,
  no timecode jump. 1080p60 UYVA on a 4-core VM: pacer wake-up p99 ≤ 40 µs, CPU conversion 4–6 ms per frame.
- Adversarial review (opus agent): protocol and NDI struct layouts correct; findings on geometry changes, unmap
  order, clock skew between processes, disk-backed mapping and Windows CI were fixed.
- Open for Niels: run `tools/ndi-spike/README.md` on a Windows PC with NDI Tools (outside service times) and
  in the streaming software on the stream PC (V-NDI-2, V-NDI-4).
- First run on Niels' Windows PC (NDI runtime 6.4.0.2, receiver on the same PC): alpha correct in NDI Studio
  Monitor (V-NDI-4 answered for that receiver: straight alpha), restart without black and `dropped=0`, NIC binding
  config applied. Idle 1080p60 UYVA: 0 skipped or dropped frames, engine → send p99 ≈ 1.7 ms. Hitches only while
  screenshots were taken. Fixed afterwards: vswhere.exe not on PATH for the NativeAOT link, argument quoting in
  `run-spike.ps1`, a frame counter that ran out of its box, and one late frame after a restart shifting all later
  timecodes by one frame. Still open: stream PC check (V-NDI-2), NIC visibility from a second machine, soak.


## 2026-12-21 (session 9: repository gates, CI and releases)

- Request from Niels: set up the repository with pull request gates, rulesets, automatic checks, free CodeQL,
  automatic builds, nightly releases after merges to `main` and automatic versioning.
- Workflows: `ci` (REUSE, actionlint, gitleaks, forbidden-terms check from a repository secret, and the reusable
  `build`: Rust, .NET, NativeAOT gateway, end-to-end smoke test, MAUI Android build and iOS compile check once the
  app exists), `pr-title` (Conventional Commits), `codeql` (actions, Rust, C#), `dependency-review`, `release`
  (nightly pre-release per merge to `main`, stable release by hand). Dependabot for actions, Cargo and NuGet.
- Every workflow checks out with plain git, because `actions/checkout` cannot fetch SHA-256 repositories.
- Versioning: `tools/ci/version.sh` computes the next version from Conventional Commits since the last stable
  tag; the first release line is 0.1. Rules are in `CONTRIBUTING.md`.
- Rulesets on `main` and on release tags are set through the GitHub API; settings that need the web interface
  are listed in the pull request.


## 2026-12-21 (session 10: version 0.1 of the application)

- Request from Niels: work autonomously until there is a working version 0.1, built from the ground up according
  to the design. Scope, shared contracts and the deliberate simplifications are in `design/v0.1-scope.md`
  (deviations D-1 to D-5, for review: CPU compositor in the engine, supervisor in C#, protobuf over stdio, one
  gateway process per NDI source, thumbnails drawn by the UI).
- Built in three rounds of parallel agents, on top of the design recommendations and spike S1:
  - `pfc-engine` (Rust): scene protocol `schema/engine/v1`, CPU compositor with golden frames, output profiles
    Audience, Stream (alpha) and Stage, cut and fade, screen window, NDI rings and preview rings, prewarm.
  - `Pfc.Domain`, `Pfc.Storage` (SQLite, FTS5), `Pfc.Import` (legacy song library, report, OpenLyrics export),
    `Pfc.Show` (one command entry point for operator and remote).
  - `Pfc.Engine.Client` (engine supervisor with watchdog, show bridge, NDI gateway host), `Pfc.Server` (pairing,
    WSS state sync, REST subset, simulator), `Pfc.Contracts` with golden JSON.
  - `Pfc.Desktop` (Avalonia operator app, NL/EN), `Pfc.App` (composition root), `Pfc.Host` (headless host).
  - `Pfc.Remote` (MAUI, Android and iOS) with its logic in `Pfc.Remote.Core`.
- Verified in the cloud (Linux, no GPU, no NDI runtime): 757 .NET tests and 97 Rust tests, including end-to-end
  tests that pair a client over HTTPS, send `slide.next` over WSS and check the pixels of the preview rings, an
  engine kill with restore, and the desktop app running on a virtual display. Measured there: search over 10,000
  songs 4 ms on average; engine restart to picture 0.1 s; a prewarmed 1080p slide 3 ms, cold 43 ms; idle engine
  load 5–6 % of one core with three NDI rings.
- Two adversarial reviews (opus agents), 29 findings, all fixed. The most important ones: pairing by typed code
  could be intercepted (now a check code on the phone and in the operator prompt, and approval is mandatory); the
  audience window could cover the operator's screen (now off until a monitor is chosen, never another monitor);
  a failed or hung engine was not recovered (watchdog, slow retry, restart button); Clear text changed the
  background; theme edits changed the live picture (now only at the next slide); Logo is a real logo screen.
- Not verified yet, needs Niels' Windows PC and phones: the audience window on a second monitor, NDI output with
  a real receiver through the whole app, pairing and paging from a real Android phone and iPhone, the legacy
  import on the real library, mDNS discovery on the LAN. The iOS app is compiled in CI only.
- Not in v0.1 (see the scope file): video and audio (B06), `Pfc.Probe` (B03), installer (B11), per-NIC NDI groups,
  measured latency norms on the production PC.
- First run on a Windows PC (the development desktop, through a separate git worktree, nothing installed): Rust
  and .NET build and all tests pass there, the NativeAOT gateway publishes (1.6 MB), `pfc-host --demo` and the
  desktop app run with the real NDI runtime (three sources, the Stream source 1080p60 with alpha), keys and Blank
  work, the app closes cleanly, and a ready-to-run folder can be built with `tools/ci/publish-app.sh`. Found and
  fixed there and in CI on Windows, Linux and macOS:
  - the CCLI report export threw on a computer that is not on UTC (the period is now whole local days; CI runs
    the .NET tests in a zone with daylight saving);
  - an NDI source without a receiver repeated its last frame at the full frame rate (8–20 % of a core per
    source); it now repeats once per second until a receiver connects (1–1.5 %);
  - ring folders were judged stale by process name, so two test runs side by side deleted each other's rings; a
    ring folder now carries the start moment of its process and is stale only when that process is gone;
  - tests that only failed on Windows (a path with backslashes inside JSON), on a busy runner (timing of single
    calls, a view model read while it was being updated) or without the X11 keyboard library on Linux;
  - the iOS app had never been compiled: one wrong event name, and the CI job now asks the iOS workload which
    versions it can target and picks the matching Xcode on the runner.
- NDI through the whole app with a real receiver (NDI Studio Monitor on the same PC, after the merge): all three
  sources arrive; the Stream source is transparent outside the text with clean text edges; the first picture comes
  about one second after selecting the source and a slide change follows at once; Blank blacks Audience and Stream
  while Stage keeps the text; the status bar shows the receiver and the Stream output turns green. Over two minutes
  at 1080p60 with alpha: 3600 new frames per minute, no repeats, no drops (one frame dropped at the moment of
  connecting), engine to send 1 ms median and 2.7 ms at p99. Cost with a receiver: 56 % of one core for the Stream
  gateway (the NDI encoding), under 2 % for the others and the engine; back to 1–2 % after disconnecting.
- Seen there, small, not yet changed: one Studio Monitor counts as two receivers (the NDI runtime counts
  connections); Logo shows a black screen when no logo image is set (the demo has none).
- Still open on that PC: a second monitor for the audience screen; phones (pairing, paging); the legacy import on
  the real library; the stream PC's streaming software reading the alpha (V-NDI-2).

## 2026-12-21 (repository: Windows installer)

- Request from Niels: the release pipeline also builds an installer.
- `installer/windows/pfc.iss` (Inno Setup 6) and `tools/ci/installer-windows.sh`: `pfc-<version>-windows-x64-setup.exe`
  with Start menu entry, optional desktop icon, upgrade in place (fixed AppId), all-users install by default with an
  optional per-user install, optional firewall rules for the app, `pfc-host` and the NDI gateway (private and domain
  networks), English and Dutch. Not code-signed yet. The NDI runtime is not included.
- `package.sh` builds the installer on the Windows runner; pull requests now package too, so the installer is tested
  before every merge.

## 2026-12-21 (session 11: README with screenshots, first run of the remote app)

- Niels asked for a README with concrete information about the tool, screenshots and a PayPal donation button.
  `README.md` now describes what the application does, the three outputs, the remote app, how to get and run it,
  the status and what is not in 0.1, and how it is built. The donation button waits for the PayPal link.
- Screenshots are in `docs/images/`. They were made in the cloud build environment on Linux with the real desktop
  app and engine on a virtual display, with an invented sample library (songs written for the purpose, the demo
  Bible). Two things were stand-ins and are named here so that nobody reads more into the pictures: the NDI runtime
  cannot be installed there, so a local stub library that sends nothing and reports one receiver per source took its
  place for the status bar; and the three output pictures were drawn by `pfc-engine render` from scenes written by
  hand to match what the app sends, with the transparent Stream frame laid over a checkerboard.
- To get pictures of the remote app, the Android app ran for the first time, on an emulator (no hardware
  acceleration, see `src/mobile/AGENTS.md`). Found and fixed: **the app crashed at start on Android.** Keep-screen-on
  was applied while the app was still being constructed, before Android had an Activity. It is now skipped until
  there is one and applied again whenever the window becomes active. Every Android build before this fix has the
  crash, including the nightly APKs.
- A second symptom, blank pages, turned out to be the emulator: its software-emulated CPU converts NaN to the
  largest integer, which MAUI then uses as the minimum size of a view. Real phones are not affected; the screenshots
  were made with a local workaround that is not in the repository.
- With that, on the emulator: pairing by address and code, the check code on both sides and Allow on the computer,
  the connection, Next from the phone (the computer and all three outputs followed), the service list and the slide
  list all work. Seen there and not changed: the first pairing request timed out after 10 s on the slow emulator
  and worked on the second try; the Remote devices screen shows "never" under *Last seen* for a device that is
  connected.
- Still open: the remote app on a real Android phone and on an iPhone (volume keys, QR scan, discovery on the LAN).
- After the Windows installer landed on `main`: the README names the installer under *Get it*. The reconnect timing
  test of the remote app failed once on the Windows build machine on `main` (3.3 s against a 2.5 s limit, with the
  server restart inside the measured time); it now takes the best of three restarts, like the other timing tests.

## 2026-12-21 (session 12: legacy import of services)

- Ask from Niels: import everything from the legacy system, not only the songs. The structure of the real library
  on the development desktop was read with Niels' approval (table and column names, row counts and file types
  only; no content left the PC and nothing of it is in this repository).
- Songs on the real library (dry run, then a real run into a temporary library that was deleted afterwards):
  1394 of 1394 songs import, none are refused. 218 warnings were false: the vendor field holds a one-digit vendor
  code, not a song number; that warning now only appears for a number of four digits or more.
- The data folder is found by itself: the folder chosen may be any folder above the legacy profile layout; the most
  recently written song database outside backup folders is used, and the report says when there were others.
- New: legacy schedules become PfC services (`--schedules` in `pfc-import`, a check box in Settings). Songs link
  to the imported songs; readings become Bible passages when that translation is loaded in PfC, otherwise text
  slides; custom slides become text slides and images, and a full-slide picture behind text becomes a background
  theme. Videos and slide-show documents are listed in the report and not imported (no video in v0.1). A re-run
  replaces the services of the same files and never touches services made by hand. On three real schedules: 20 song
  items, 11 text slide items, 16 images, nothing refused; the readings stayed text because no licensed Bible is
  loaded yet.
- Not imported, on purpose: the legacy Bibles (licensed files of their own; load a licensed Zefania XML instead),
  the legacy themes (they store only changes from built-in defaults, so there is almost nothing to carry over), the
  media library as such (pictures come along with the services that use them), schedules in the old format, and the
  song history.
- Open for Niels: run the import in the app on the real library and compare a few services side by side; most
  schedules live in a cloud-synced folder and are downloaded when read (about 7 GB), so pick a subfolder first.

## 2026-12-21 (session 13: plan for a better operator interface)

- Niels asked for a plan to improve the operator interface, inspired by a commercial reference he likes, and to have
  it built in separate threads afterwards. The reference was only looked at on screen; nothing was changed in it or
  copied from it. The findings are kept privately.
- Result: `design/07-ui-refresh.md` with a sketch of the main window, the palette (contrast calculated), the menu
  structure and nine work packages. UX0 cuts the shared files and goes first; UX1 to UX7 can then run in parallel; UX8
  brings it together.
- The comparison with the current app was made from the version 0.1 screenshots in `docs/images`. No code was changed.

## 2026-12-21 (session 14: donation button)

- Niels asked for the PayPal donation button and pointed to his other public repository for the link (D13).
- The README has the button under the title and in a new section *Support the project*; `.github/FUNDING.yml` makes
  GitHub show a Sponsor button on the repository.

## 2026-12-21 (session 15: logo)

- Niels chose the logo from seven concepts: a window of slides whose light panes form a cross (D14).
- The masters are in `design/brand/`, with a simplified drawing for 32 px and below. The Windows app (executable and
  every window), the installer, and the remote app (icon and splash) use it; the README shows it.
- Open: look at the icon on a real iPhone and Android phone. A trademark search was limited to a quick web search.

## 2026-12-21 (session 16: songs from CCLI SongSelect)

- Niels asked whether PfC can be linked to CCLI, and otherwise for a browser in the app with an Import button.
- Research (`analysis/ccli-integration.md`): the SongSelect partner API is closed to new partners, so there is no API
  route. The SongSelect terms give a subscriber online access and downloads, with a weekly limit, and the site guards
  against automated clients. Reading the pages from the app was therefore not built.
- Built: the screen *Import from SongSelect* (menu). It shows SongSelect in the platform web view; the user signs in
  and uses the site's own download button; PfC watches the download folder, shows the song it found and stores it on
  **Import**, optionally straight into the open service. A file picker and "paste copied lyrics" do the same. Lyrics
  text, `.usr` and ChordPro are read; title, authors, copyright, CCLI song number and sections are stored. A song with
  the same CCLI number is replaced and keeps its id, songbook and fitting arrangements.
- Tests use invented text only. Not yet tried with a real SongSelect account (sign-in in the web view, today's exact
  download layout): that is for Niels on the Windows PC. If the web view is refused by the site, *Open in my own
  browser* gives the same result.
- For the interface renewal (UX packages): the entry point is one menu item bound to `OpenSongSelectCommand`; the screen
  is self-contained (`SongSelectViewModel`, `SongSelectView`).

## 2026-12-21 (session 17: German and French)

- Ask from Niels: support German and French next to English and Dutch.
- The operator app, the remote app and the Windows installer now come in the four languages. The operator app keeps its
  language choice in Settings (applied on restart); the remote app follows the language of the phone. The list of
  languages is in one place, `Pfc.Domain/UiLanguages.cs`; the tests check every language for missing keys and
  placeholders.
- Status messages of the engine, the NDI gateways and the remote server were English in every language; they are
  translated now, Dutch included (`Pfc.App/Resources`).
- Bible references: German and French book names and abbreviations are recognised ("5. Mose 6,4", "Jean 3.16"). A
  passage is shown in the language of the Bible translation, German with a comma ("Johannes 3,16").
- The Dutch remote app now uses the same words as the operator app ("Leeg", "Remote-apparaten").
- Still English: the import reports, technical error details, the column headings of the CCLI export, the user guide.
- Open: a native speaker has not read the German and French texts yet. The translated iOS permission prompts have not
  been seen on a device.

## 2026-12-21 (session 18: download of free Bible translations)

- Ask from Niels: a function that downloads all publicly available Bibles from the internet (D16).
- New module `Pfc.Bibles` with the console tool `pfc-bibles`: a catalogue of 41 translations in 22 languages
  (`catalog.json`), a downloader (HTTPS, pinned revision, exact size and SHA-256 checked before anything is read, one
  transaction per translation) and readers for OSIS and USFX; Zefania files use the existing import.
  `BibleRepository.ImportVersesAsync` stores a verse stream. `docs/bible-downloads.md` is the page for people, with
  the licence of every translation.
- Licence rule: only public domain, CC BY and CC BY-SA; the catalogue parser refuses anything else, and Creative
  Commons entries carry their copyright line into the licence note of the stored translation. Three texts of the
  source collection were left out (two with a doubtful public-domain status in the European Union, one unfit for
  projection); the page names them.
- Checked for real from the build container: all 41 translations downloaded, verified and converted in about half a
  minute (1.14 million verses, library about 190 MB); spot checks of well-known verses in every translation. The
  main text defects that come from the source files are recorded as remarks in the catalogue.
- Review (independent, with its own converter compared verse by verse against the result): no verse missing or
  extra in the 36 OSIS and USFX files. Fixed after it: inline cross-references and acrostic headings that ended up
  in verse text, punctuation stored as control characters in one source, a download that stalls (now given up after
  a minute without data), a redirect to another server (refused), and library errors that stopped a whole batch.
- No Bible text is in the repository: the tests serve invented text through a fake HTTP handler.
- Not done here, on purpose: the screen in the app. The operator interface is being renewed in parallel, and the new
  Bible screen will call `BibleDownloader` (`GetStatusAsync`, `InstallAsync`, `InstallManyAsync` with progress and
  cancel) and show each translation's licence note. Until then the tool is `pfc-bibles`, which ships with the app.
- Open: a French public-domain translation (the collection has none; it needs a second pinned source); whether the
  catalogue should also be refreshable without a new PfC release.

## 2026-12-21 (session 19: dependency updates)

- Ask from Niels: analyse the Dependabot pull requests and bring them into the code base.
- Updated: protobuf runtime and `Grpc.Tools`, `Microsoft.Data.Sqlite` 11 with SQLite 3.53 (the package supports .NET 10),
  the MVVM toolkit in the remote app, the test SDK 18, the xunit runner and the .NET analyzers 11.
- The new protobuf runtime has a global namespace `Pb`, so the alias for the engine contract is now `EngineV1`.
- `ci-gate` let failed tests through when no macOS runner was available; only passed or skipped jobs count now. The
  release no longer waits for the iOS compile check.
- Two tests that restart the engine could read the state between the old and the new process; they now wait for the new
  process id.

## 2026-12-21 (session 20: central server and library sync)

- Ask from Niels: a web server on .NET 10 with a Blazor front end, hosted in Docker or as an Azure Web App, where
  songs, Bibles, themes, media and so on are managed for the whole church, with a sync to the application. Added
  during the session: a front-end design for managing the aspects of a service, accounts with roles and rights, and
  sign-in through an identity provider (OpenID Connect).
- Design first: `design/08-central-server.md` (purpose, decisions CS1–CS7, what is stored, sync protocol v1, the
  application side, front-end design, security, configuration, hosting, acceptance).
- Built: `Pfc.Central.Contracts` (wire types), `Pfc.Central` (storage on SQLite or PostgreSQL through one model, a
  library store with one revision counter, files by hash, accounts with four roles, device enrolment, the sync API,
  the Blazor pages: services with the tabbed editor, songs, Bibles, themes, media, devices, users, activity, my
  account), `Pfc.Sync` (client and engine), library migration 4 (sync links), a sync service in `Pfc.App` and a
  page "Central library" in the settings window of the desktop application.
- Hosting: `src/dotnet/Pfc.Central/Dockerfile` (non-root, health check), `deploy/central/` (compose files for SQLite
  and PostgreSQL, a Bicep template for Azure), `docs/central-server.md`.
- Verified here: the server tests on SQLite and on PostgreSQL 17 in a container; the sync engine against the real
  server through the real HTTP API (first sync, changes, deletes, drafts, push, conflict copy, revoked device); the
  pages in a real browser at desktop and phone width; sign-in through an identity provider against an in-test
  provider (in CI) and a separate standards test provider over HTTP and HTTPS; the container image built, started
  and healthy; the Bicep template compiled.
- Not verified: a real deployment on Azure (nothing was deployed there), the sign-in against the identity
  providers named in the guide, a TLS reverse proxy in front of the container, the desktop settings group in the
  running application on Windows, large files near the size limit.
- Known limits, also in the guide: the web pages are English only; services go from the server to the application
  and not back; with "send my changes" on at several computers that hold the same imported library, the server
  gets each song once per computer (switch it on at one); a service that is open in the application's editor is
  not refreshed when a sync rewrites it; a Bible with the same translation id as a central one is replaced by it.
- Seen and not changed (outside this work): the song search of the application folds accents with
  `String.Normalize`, which does nothing under the repository's invariant-globalisation setting, so the search
  probably does not ignore accents. To be checked in the application itself.
- Found by the end-to-end tests: the container image lacked the Blazor script (the restore ran on the project files
  alone), so no page reacted while the health check still answered. Fixed in the project file; CI now runs the
  Playwright suite (`tests/central-e2e`, 52 tests) against the built image and checks that the script is served.
- After merging `main`: saving an arrangement from the slide grid goes through `Pfc.Sync.LocalEdits` like the other
  edits, and `Pfc.Central` uses the same native SQLite package as `Pfc.Storage`.

## 2026-12-22 (session 21: the new interface joined up and reviewed)

The seven packages of `design/07-ui-refresh.md` were built on the foundation (UX0, pull request 14):

- UX1 (30): menu bar, tool bar and flat status bar; Shortcuts and About; one command per function.
- UX2 (31): services and library as sources with their contents below; drag, context menus, Undo bar.
- UX3 (26): slide tiles with section colours; grid, text and list views; one-row arrangement bar.
- UX4 (24): Live column with one picture and output tabs, layer rail and quick inputs; preview frames copied only for
  pictures on screen.
- UX5 (23): settings, outputs and phones in one window with search; imports go on when it is closed.
- UX6 (33): song editor and themes inside the Edit workspace; a whole song can be pasted as text.
- UX7 (27): Bible workspace and the "Download free Bibles" page.

UX8 joined them up:

- Audience screen: one rule in the engine and the application. A stored monitor rectangle is the choice; the stored
  monitor name must agree with it and every monitor that was connected at the moment of choosing must still be there
  (new settings `outputs.audience_monitor_name` and `outputs.audience_monitor_layout`, contract fields
  `Display.monitor_name` and `Display.monitor_layout`). The set of monitors was added after a second review: on Windows
  the name is that of an output slot, which the remaining screen can take over. The number only counts without a
  rectangle. A window that does not stay on its own monitor is closed and not opened again by itself. Nothing opens on another monitor. A window whose monitor goes is closed
  within half a second and opens again when the monitor is back; the switch stays on meanwhile. An unreadable rectangle
  means no monitor. A monitor with a changed resolution must now be chosen again. The engine reports a changed monitor
  list by itself, so the Outputs page follows what is plugged in.
- Loading another service and coming back carries on where it was left (as long as nothing went live from the other one);
  when the item that was reached has been removed meanwhile, "next" is the first item that came after it. An item removed
  and put back with Undo carries on inside it. A service brought back with Undo keeps its id.
- Removed: unreachable shortcut cases, the Bible form in the source panel (the panel now opens the Bible workspace), the
  old Outputs and Remote windows and 47 unused strings in all four languages.
- File ▸ Import has songs and services, Bible from a file, download free Bibles and SongSelect.
- Translated in four languages: Bible download failures, catalogue language names and notes, and the legacy import report
  and messages. Key names are written "Ctrl" in every language.
- Every save of an item loaded in an editor goes through `Pfc.Sync.LocalEdits`; a test fails on a new direct save.

Choices that wait for Niels' review:

- A monitor chosen before this change has no stored name or set of monitors and is known by its rectangle alone until
  it is confirmed once with the button on the Outputs page. Doing that on the production PC closes the gap.
- When any monitor of the moment of choosing is unplugged, moved or set to another resolution, the audience window
  closes (or does not open) until things are as they were or the monitor is chosen again: a dark screen was judged safer
  than a guess. Plugging in an extra monitor does not close it.
- Two identical monitors that are swapped between ports cannot be told apart on Windows (same place, size and slot
  name). Reading the monitor's own identity from the system would settle that; it needs Windows-only code that cannot be
  tested in the cloud.
- At the last slide of a service, leaving the service and coming back leaves "next" empty (the end was reached).

Open points:

- The audience monitor rule is tested with invented monitor lists; unplugging a real projector has not been tried.
- A window that cannot be created is retried every two seconds without a growing pause.
- The monitor number, rectangle, name and set are stored as four settings, not in one transaction.
- `ShowController`: after the live item was removed, a second edit of the service does not move the remembered place.

- Check F1 to F4 from an open menu or popover on real Windows.
- German and French texts have not been read by a native speaker.
- An output edit that was never applied still goes live at the next start.
- Space on a focused button in a secondary window pages the live slide.
- The Outputs and Phones pages keep listening while the window is closed.
- The output tab chosen in the Live column is not remembered.
- A custom section name with a space breaks arrangement label lists.
- Escape does not cancel a chip drag.
- The licence note of a downloaded Bible ("Public domain. …") is stored and shown in English.
- Placeholders of the legacy import, such as "(untitled 4)", are stored in the language of the import run.
- No test finds unused strings.

Choices for Niels to review:

- Chorus green and red are used only for live.
- Blank and Logo are beside the live picture.
- Settings, outputs and phones are one window.
- The Live column stays visible while editing.
- The fields of a quick input are emptied when their layer leaves the screen.
- Ctrl+M and Ctrl+L bring a hidden Live column back.
- The layer rail stays lit during Blank.
- Arrowing through the services opens each one.
- Save keeps the song editor open.
- Transition and logo apply at once.
- A monitor with a changed resolution must be chosen again.
- "Ctrl" is the key name in German too.

## 2026-12-22 (session 22: the whole suite tested end to end)

- Ask from Niels: have the whole suite running and tested with evidence, the web application with Playwright.
- Run on `main` after pull request 44: all .NET and Rust tests, the Playwright suite against a local server, and the real
  desktop application with the real engine on Linux with a virtual display: live output, engine killed and restarted, a
  Bible download, the legacy import of an invented library, a SongSelect file, and the sync with a local central server
  through the page "Central library" (enrol, receive, send, conflict, revoked device, sync at start).
- The connection code of the remote app was run against that same application: pairing with check code and approval, paging
  and Blank. NDI, the new interface on Windows and a real phone were not part of this session.
- Found and fixed (pull request 45): a song changed by a sync kept its old slides in the open service; after opening the Edit
  workspace the paging keys still moved the live slide and Ctrl+S did nothing; releases carried the screenshots of the
  end-to-end tests; table headings of the central server broke inside a word; a flaky test of the remote app.
- Checked: the song search ignores accents in imported songs (the doubt noted in session 20).
- Fixed after that: the remote app pointed to "Remote devices", a page that is now called "Phones"; "1 slides" in the heading
  of an item with one slide.
- Seen and not changed: the result line of the legacy import stands
  against the edge of the page; the translation name shows twice behind "Next" for a Bible passage; in preview mode, Take
  uses the text as it is after a sync or an edit, not as it was previewed.
- Added in the morning, on a Windows PC, with commit `7fd33e9` and the package of nightly.38: tests, live output, NDI (three
  sources, a receiver on the same PC, no lost frames), the remote API and the import of the real legacy library; nothing failed.
  The deployed central server (an older build) passed too: pages, a song and a service, a read-only sync of the whole library,
  deletions reaching the device, revoking, signing out. The Android app paired and paged on an emulator.
- Open after that: the first start of a new version took 26 to 41 seconds until the engine and NDI ran (cause unknown, later
  starts under 2 seconds); the log names version 0.1.0.0 and not the nightly; the application and the tests always write to the
  log folder of the user, also with a scratch library; NDI showed gaps of up to 146 ms between frames without loss, possibly
  caused by the test receiver; the programs are not signed; the Devices page of the central server cannot remove a revoked device.
- Not tested: the installer on that PC, a second monitor, NDI to another PC, a real phone, iOS.

## 2026-12-22 (central server in use at the pilot site)

- The central server runs on the pilot site's own server behind a reverse proxy, internal only, with the legacy song
  library (1394 songs) in its database. The sync was tested with those songs through `pfc-sync`: send, receive, a change
  on the server, a service that becomes ready and is deleted again, a read-only computer and a conflict.
- Niels signed in through the self-hosted identity provider. The first attempts ended in 502: nginx refused the answer of
  `/signin-oidc` because the sign-in cookies did not fit in its default buffer. With `proxy_buffer_size 32k` it works;
  `docs/central-server.md` now says so.
- Seen in the web pages, not changed: times are shown in UTC, "Last changed" shows the technical prefix `device:`, and the
  sign-in page is English only.

After the first sign-in Niels asked for two things, built the same day:

- **Logo and styling of the suite.** The pages now show the logo (navigation, sign-in pages, browser tab icon) and use
  the colours and corner radius of the operator application's tokens.
- **Import from SongSelect in the web pages** (`/songs/import`, for people who may change the library): open
  SongSelect in a new tab, add the downloaded files or paste the text, check the list, import. A song with the same
  CCLI song number gets the new text and keeps its id, songbook, language and fitting arrangements. The server never
  contacts SongSelect. On Niels' request the code is shared: the new project `Pfc.Import.Songs` holds the file reader
  (`SongSelectFile`, `LyricsParser`, moved from `Pfc.Import`) and the merge rule (`SongSelectMerge`, taken out of
  `SongSelectImporter`); the desktop application and the server each only store the result in their own way.
- Verified: unit tests for the merge rule and the server import, three new end-to-end tests (upload, preview, replace
  by pasted text, logo and icon served); the whole solution's tests and the end-to-end suite pass. Not verified: a
  real SongSelect download in the web page (the tests use invented text).

Later that day Niels asked for an import with fewer steps: no other tab, no download and upload by hand, with an
iframe as an idea.

- **An iframe cannot work.** SongSelect answers with `X-Frame-Options: SAMEORIGIN` and a `frame-ancestors` list of its
  own sites (one request to its start page, read from the pilot site's PC). Passing the site through our server or
  reading its pages is ruled out by its terms (`analysis/ccli-integration.md`).
- **Built instead** on `/songs/import`: a button that opens SongSelect in a window beside the page; "Choose the folder
  for SongSelect downloads" (File System Access, so Chrome and Edge only; browsers refuse the Downloads folder itself,
  so it must be a folder inside it that the downloads are saved to), after which the page picks up every new lyrics
  download with a CCLI song number by itself, the way the desktop application watches the downloads folder; new songs go into the library at once, a song
  that exists already waits for a check; a button that reads the copied lyrics from the clipboard; a larger drop area.
  The script is `wwwroot/js/songselect.js`, the first script of our own in the server.
- Verified: an end-to-end test with a stand-in folder (a new file is added by itself, an older file and a file that is
  no song are passed over, the same song again waits and replaces after a click). Not verified: the real folder
  picker and a real SongSelect download (neither can be driven from a test), and the position of the window on a
  second monitor.


## 2026-12-22 (session 23: theme editor with movable blocks)

- Ask from Niels: the theme editor lacks many functions; make it work with movable blocks and predictable components, and
  make kinds of themes for Bible texts, songs and regular presentations.
- Built: blocks in the theme model with templates per kind; drawing in the engine (fill, border, corners, picture, own
  text style, shrink to fit) and in the thumbnails; the editor with canvas, list of blocks, inspector, guides, undo and a
  colour picker (`Avalonia.Controls.ColorPicker`); a default theme per kind; a gallery that offers what suits the item;
  title and subtitle lines in text slides; the web pages show blocks and keep them.
- Existing themes keep their picture (golden frames unchanged) and their content hash, so the sync sees no changes.
- Found while testing: taking back a default theme failed on a NOT NULL column.
- Found by an independent review and fixed: keys reached the live slide when a button of the editor lost the focus;
  messages in the dark text colour of a light theme; themes with blocks passing through older versions of the application;
  the cost of transparent blocks; blocks larger than the limits; WebP pictures that the engine could not read.
- Changed for existing content: a text slide whose first line starts with `# ` now shows that line as a title, without the mark.
- Open: the deployed central server must be updated before themes with blocks are sent to it; the canvas and the
  thumbnails approximate the line breaks of the engine; not tried on Windows, a second monitor or with NDI.


## 2026-12-22 (session 24: song lines per output)

- Ask from Niels: store a song as its lyrics are, set per output how many lines show at a time, and let the output with the
  fewest lines decide the click (D18).
- Built: the division in the domain (`SongDivision`), an own text per output in the scene and the engine, the stage's "next"
  after its whole block, three rows on the Outputs page in four languages, the editor's slides follow the setting. A change
  during a service leaves the screen alone; "next" then repeats lines where needed and never skips one. Phones and the grid show the clicks.
- With a theme made of blocks every output gets its own lines and its own slide number in the blocks.
- Measured on the pilot site's library (counts only): in 534 of the 784 songs with labels, a blank line cuts a labelled verse
  or chorus in pieces, and the import made a verse of its own of each piece. `LyricsParser` now adds such a piece to the
  section before it when the song labels its verses. Songs without labels stay as they were: nothing says which blocks
  belong together.
- Found by an independent review and fixed: a change to more lines in the middle of a verse skipped the lines that had not been
  shown, and the preview and the place in a service that was left did not move along.
- Open: songs that were imported before keep their pieces until they are imported again, which replaces the text and the
  arrangements in the library. The place of the text on the stream still comes from the theme. Not tried on Windows, with NDI
  or with a real phone.


## 2026-12-29 (session 25: imported songs whole again)

- Niels chose to import the pilot site's songs again after a backup, and to add the songs that were new in the legacy
  system since then.
- Found in the trial on a copy: a song with two different "Tag" labels lost lines in its order; fixed in `LyricsParser` (PR 52).
- Done with `pfc-sync` (counts only): the old import linked to the songs on the central server, the new import over the same
  library, then a push. 424 songs updated, 8 added, no conflicts; one new song was left out because it is probably on the
  server already. Read back from the server: 1403 songs, the sung text of the songs that were there is unchanged.
- The number of songs that changed is 424, not the 534 measured in session 24.
- To remember: the first sync links songs by equal content only. A library made with a changed importer must therefore not be
  pushed as a new library, or every changed song comes in twice.
- Open: the songs have not been looked at in the application yet.


## 2026-12-29 (session 26: profile photo)

- Ask from Niels: as a user I want to be able to set a profile photo.
- Built in the central server: choose, cut out (drag, arrow keys, zoom), save and remove under **My account**; the photo or
  the initials in the menu and on the Users page. Database schema version 3 (`users.PhotoVersion`, table `user_photos`).
- Verified: unit tests on SQLite and PostgreSQL (also the upgrade from versions 1 and 2) and an end-to-end test in Chromium.
  Not verified: a real phone, Safari and Firefox.
- Found by an independent review and fixed: dragging relied on a browser property that older phones lack (it could save a
  blank photo), and a large picture that loaded late could replace a later choice.
- Open: the deployed server must be updated; make a fresh backup of its database first, because the version before
  this one refuses the upgraded database.


## 2026-12-29 (session 30: preferred language of the church)

- Ask from Niels: set one language for a church. Made precise by him: for the web pages and the application, the
  administrator chooses only the preferred language, and every user can choose another (D22).
- Built: a Settings page on the central server, the own language under "My account" and on the sign-in page, the language in
  the sync's `info`, and "Preferred language of the church" as the first choice in the application's settings.
- The web pages were English only. The shell, the sign-in, setup, account, users, devices, activity and settings pages and all
  refusals are now in four languages, with the same checks as in the application. The library and service pages followed
  in a second pull request, because other work changed them at the same time.
- Open: nobody who speaks German or French as their first language has read those texts; the phone app is not covered.

## 2026-12-29 (session 27: media by drag and drop)

- Ask from Niels: adding media must support drag and drop, in the web pages and in the desktop application (D19).
- Built, web: one file field that takes dropped files (`FileDrop`), anywhere on the page, on the media page and on the page
  of a service, several files at a time. A drop beside it no longer makes the browser leave the page. The two
  upload routines became one (`MediaUploadService`); leaving the page during an upload is now an ordinary failed upload.
- Built, desktop: pictures dropped on the items of a service (at the line), on another service in the list, or on the slides.
  Other files are named in a message. Pictures are copied to `media` next to the library, also when chosen in the dialog.
- Found by an independent review and fixed: uploads stopped when another tab of the service was opened; a slow copy could land
  in another service or place, and moved the selection away from the running song; pictures the engine cannot read (GIF, TIFF,
  HEIC) passed without a word, now the Check tab names them; a full disk or locked database ended the web page.
- Verified: unit tests; headless window tests with Avalonia's own drag events; end-to-end tests in which Chromium gets the
  drag from its debugging interface with real files on disk.
- Not verified: a real drag from Explorer or Finder into the desktop application, and the deployed server.

## 2026-12-29 (session 28: theme editor in the web pages)

- Ask from Niels: the theme editor with movable blocks in the web pages of the central server as well (D20).
- Built: the editing logic moved from the desktop application to `Pfc.Domain.ThemeEditing`, so both editors behave the same; the
  web editor with templates per kind, dragging, resizing, guides, keys, undo, the list of blocks, a separate title slide
  and pictures from Media in blocks. The sync takes pictures in blocks along, both ways. No change of the database.
- Verified: all .NET tests, 110 shared cases for the arithmetic of a drag in C# and JavaScript, and end-to-end tests in Chromium
  on a laptop and a phone size.
- Found by an independent review and fixed: Backspace in the name of the theme deleted a block; themes with a picture in a
  block were doubled by a second computer with the same library, or became a local copy in an open editor; a picture that
  the server refused once was never offered again; quick drags over a slow connection undid each other.
- The server keeps the pictures in blocks when an older version of the application sends a theme without them.
- Open: the deployed server must be updated, before the computers; not tried on a real phone, in Safari or in Firefox.


## 2026-12-29 (session 32: Bible download on the central server)

- Ask from Niels: a tool that downloads Bibles straight from the internet, in the web pages and in the application. The
  application had one since session 18; the central server had only the upload of a file.
- Built: page **Bibles ▸ Download free Bibles** on the central server (search, choose several, progress, cancel, licence per
  translation). What both need moved out of `Pfc.Bibles` into the shared project `Pfc.Bibles.Catalog`; the server stores
  the result as a Zefania file, the one format of the sync protocol, so nothing changes for the computers.
- Verified with the real files: all 41 translations through the route of the server and through the route of the
  application give the same 1,144,820 verses, names and licence notes; unit tests including download, sync and import on a
  computer; end-to-end test in the browser with two real downloads.
- Then a second source, also in the application and in `pfc-bibles`: the live list of eBible.org, filtered on the licence rule
  (453 translations in about 280 languages; the built-in list has 41 in 22). Source and search box on both download pages.
- Verified: 150 real archives, among them all Dutch, English, French, German and Spanish ones, pass the checksum and licence
  checks, and the number of verses is that of the site's own list, apart from verse ranges and the Greek Esther and Daniel.
- Open: the deployed server cannot reach the internet yet; a real download there is untested.


## 2026-12-29 (session 29: AI tools operate the desktop application)

- Ask from Niels: give the desktop application a good integration with AI tools such as Claude, so that it is easy to operate.
- Built: an MCP server in `Pfc.Desktop` (`Ai/`) with 27 tools to look things up, prepare services and songs, and operate the screens;
  `pfc-desktop mcp`, the program that an AI tool starts and that passes calls to the running application over a named pipe of
  the user; the settings page *AI tools* in four languages with a switch for access, a separate one for live control, and *Connect
  Claude* (an extension file for the Claude desktop app); an item in the status bar while access is on. Guide: `docs/ai-tools.md`.
- The names of tools and arguments follow the same pattern as those planned for the web application (`desktop_…` next to `central_…`).
- `ModelContextProtocol.Core` stays at 2.4.1: from 2.5 on it brings libraries of .NET 11 that clash with the other programs in the
  same folder.
- Verified on Linux with the published application and the engine: another MCP client (the TypeScript SDK) made a service, opened it,
  was refused live control, got it after the switch, showed a slide and fetched the pictures of all three outputs. The extension
  file passes the validator of its format.
- Found by an independent review and fixed: the bridge kept its end of the pipe open (after a restart the application could look
  "taken" on Windows); a file left by a crash kept the name taken elsewhere; a call cancelled half way left the open service and the
  show out of step; the open service could be renamed during a service without live control.
- Not verified: installing the extension in the real Claude desktop app, and the whole on Niels' Windows PC.

## 2026-12-29 (session 28, continued: theme pages in four languages)

- The list of themes and the theme editor in the web pages now follow the chosen language: Dutch, German and French beside English
  (`Resources/Themes*.resx`), with the same names of kinds, blocks and templates as in the desktop application. The invented texts on
  the sample slides follow it as well.
- Open: nobody who speaks German or French as their first language has read these texts.

## 2026-12-29 (session 31: API and MCP server)

- Ask from Niels: give the web app an API, and make an MCP server for it that anyone can host.
- Built: the library API `/api/v1` with personal API keys and an OpenAPI description, the page **API keys**, and
  `Pfc.Central.Mcp` with 19 tools (standard input and output, or HTTP with a key per client or an identity provider),
  with a container image and a compose file.
- Verified: unit tests on SQLite and PostgreSQL; the MCP server as a real process against a real server; both container
  images together with the end-to-end tests in Chromium; Claude Code and the MCP Inspector connect to it.
- Found by an independent review and fixed: changes that an assistant makes side by side refused each other (items now go
  in one call, and changes of one service take turns); a saved change could be reported as failed; an old mistake in a song or
  service blocked every other change; an older MCP server emptied fields it did not know; behind a proxy, sign-in with an
  identity provider pointed to an http address.
- The steps for the MCP image in CI come in a separate pull request.
- Not verified: OAuth with a real identity provider or a web connector (a test provider only), Claude Desktop, Azure.
- Open: the deployed server must be updated, with a fresh backup of its database first.

## 2026-12-29 (session 33: every output on a screen or over NDI)

- Remark from Niels: the "Audience" and "NDI" indicators at the top right are wrong. There are three outputs, Audience, Stream and
  Stage, and each must be able to go to a local screen (such as HDMI) or over NDI (D24).
- Built: a screen and an NDI switch per output, from the settings to the engine; three buttons in the tool bar with a popover per
  output; three screens in the Outputs menu; the Outputs page with one section per output. Settings of earlier versions keep working.
- Safety: the monitor rules of the audience screen now hold for all three. Two outputs on one monitor are refused by the page, the tool bar
  and the engine. Switching one NDI source leaves the processes of the others running (tested on their process ids).
- Verified on Linux with the real engine on a virtual display: the stream and the stage each alone on the screen, a second output for the same monitor
  refused, and all three as normal windows at once.
- Found by an independent review and fixed: a switch in the tool bar now changes only its own output, so a failed switch or a window
  that was just closed no longer affects another one; a window that landed on the wrong monitor is not opened again by a switch of
  another output; a source switched on while the engine restarts starts anyway.
- Not verified: two or three real monitors on one Windows PC.
- For Niels: unplugging the stage monitor also closes the audience window when both were connected at the moment of choosing. That is
  the existing safety rule (a dark screen rather than the wrong screen); with three screens it will happen more often.

## 2026-12-29 (session 34: the server in the releases)

- Remark from Niels: the nightly releases hold no package for the server.
- Built: every nightly and stable release now has the Docker images of PfC Central and of its MCP server (Linux, x64), in the container
  registry (`ghcr.io/nielsverhoeven/pfc-central` and `pfc-central-mcp`) and as files on the release page; the release notes say how to
  get them. The images are the ones the end-to-end tests ran against, plus the licence texts and labels.
- The compose files use the ready-made image instead of building one; `docs/central-server.md` still says how to build it yourself.
- Of the images, as of the releases, the newest 10 nightlies stay; stable versions are never removed.
- Verified before the merge: both images packaged, pushed to a test registry and started from there with the compose files, from a
  folder without the repository.
- Not built: an image for ARM (for example a Raspberry Pi).
- Also fixed, because it stopped the checks on `main` and here: on Windows a test now and then found the engine not back within 30 s
  after a crash. The log of that run shows output arriving seconds late, because reading the output of the engine and the gateways held
  the threads that everything else needs. Each output now has a thread of its own, and a start signal that did arrive is no longer
  treated as missing. A new test with a full thread pool fails on the old code. That this was the whole cause is likely, not proven:
  the original failure does not occur on every run.

## 2026-12-30 (session 35: the logo in the installer)

- Remark from Niels: the installation file has no logo yet.
- Found: the file itself has had the icon since the logo was chosen, and Windows shows it. The windows of the installer still had the
  standard pictures of Inno Setup (a box with a disc).
- Built: the logo at the top right of every window and large in the last one.
- Verified on a Windows runner with a small test installer, old and new next to each other: the file in Explorer, the first and the last window.

## 2026-12-30 (session 36: code signing)

- Ask from Niels: apply to the SignPath Foundation for free code signing (D26).
- Checked against their conditions: the Windows package holds only open-source libraries, the .NET runtime and Microsoft's own files
  that come with it; the NDI runtime is not in it. The installer has an uninstaller.
- Built what the conditions ask of the repository: a code signing policy, a privacy policy, a mention on the release page, and the same product
  name and version in the file properties of every binary (until now every library had its own name, and the engine had none).
- Open: the application itself (Niels must accept the conditions), and signing in the `release` workflow once the
  project is accepted. The conditions ask for a verifiable reputation, which a project of nine days can hardly show.

## 2026-12-30 (session 37: WinGet prepared)

- Ask from Niels: prepare what is needed for releases through WinGet (D25). Nothing has been submitted to Microsoft.
- Built: the manifest (`installer/winget`), and the workflow `winget.yml` that fills it in for a stable release, validates it,
  installs and uninstalls the application with WinGet, and submits it only when the repository variable `WINGET_SUBMIT` is `on`.
- Found and fixed: `pfc-engine.exe` needed `VCRUNTIME140.dll`, which is not in our packages and not on a clean Windows. On such a PC the
  engine would not start. The runtime is now linked into the engine, and the build checks it.
- Open for Niels: approve the first stable release, create the token and switch the submission on (`docs/winget.md`).
