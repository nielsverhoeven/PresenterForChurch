# <img src="design/brand/icon.svg" alt="" width="40" height="40" align="top"> Presenter for Church

[![ci](https://github.com/nielsverhoeven/PresenterForChurch/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/nielsverhoeven/PresenterForChurch/actions/workflows/ci.yml)
[![Licence: GPL-3.0-only](https://img.shields.io/badge/licence-GPL--3.0--only-blue.svg)](LICENSE)
[![Donate via PayPal](https://img.shields.io/badge/Donate-PayPal-00457C?logo=paypal&logoColor=white)](https://paypal.me/nielsverhoeven93)

Open-source presentation software for church services. Presenter for Church (PfC) puts songs, Bible passages and
text slides on the screen in the room, sends the same show over the network as **NDI sources** for the live stream,
and lets a **phone or tablet** (Android, iOS) page through the slides. It is a new package, built from scratch, and
free software under GPL-3.0-only.

![The operator screen: menu bar and tool bar at the top, services and library on the left, the slide grid with the arrangement bar in the middle, the Live column with the picture of the chosen output on the right](docs/images/operator-main.png)

*The operator screen of version 0.1. All text in the screenshots on this page is invented sample content.*

## What it does

- **Run a service from a slide grid.** Build a service from songs, Bible passages and free text slides. Click an
  item to see its slides, click a slide and it is live. Next and previous work from the keyboard, as do Blank (F1),
  Logo (F2), Clear text (F3) and Clear all (F4); the number keys jump to a verse and `R` and `B` to the chorus and
  the bridge of the live song.
- **Three outputs from one show.** *Audience* is the full picture for the room, on a monitor or projector and as an
  NDI source. *Stream* carries only the text on a transparent background (alpha), ready to lay over the camera
  picture in the streaming software. *Stage* shows the current and the next text and a clock for the people on stage.
- **NDI over the network.** Each output is an NDI source of its own (`PfC Audience`, `PfC Stream`, `PfC Stage`), in
  1080p, sent by a small gateway process per source. A source that nobody receives costs no encoding work, and when
  the render engine restarts the receivers keep the last frame.
- **Remote control on a phone.** One app for Android and iOS: previous and next, the live and the next text, the
  service list, Blank and Logo, and the volume keys as slide buttons on Android. A device pairs with a six-digit code
  or a QR code, and the operator confirms it on the computer before it gets access.
- **Songs.** A library with full-text search (also by songbook number), a song editor with verses, chorus and
  bridge, and arrangements that set the order of the sections per song.
- **Bible.** Import a translation from a Zefania XML file and add a passage to the service by reference. No
  translation is included; you need a licence for the one you load.
- **Themes.** Font, size, colours, shadow and outline, margins, lines per slide and a background colour or image,
  with a preview while you edit.
- **CCLI.** The licence number in the footer of song slides, a log of every song that went live and a usage report
  as CSV.
- **Songs from SongSelect.** With your own SongSelect subscription: search and download a song in the built-in
  browser, press Import, and it is in the library with its authors, copyright and CCLI song number.
- **Import from a legacy system.** A command-line tool and a screen in the app bring an existing song library into
  the PfC library, with a report of what was imported and what was skipped.
- **English, Dutch, German and French** user interface.

## The three outputs

| Audience | Stream (alpha) | Stage |
|---|---|---|
| ![Audience output: the text on the theme background with a footer line](docs/images/output-audience.png) | ![Stream output: only the text, the rest is transparent (drawn here as a checkerboard)](docs/images/output-stream.png) | ![Stage output: the current text large, the next text small, the item title and a clock](docs/images/output-stage.png) |
| Everything, for the room | Text only, the rest is transparent (the checkerboard) | Current and next text, and the clock |

Frames as the render engine draws them. Each output goes to a screen of the computer (a monitor or projector, for
example over HDMI), over NDI, or both. That is set on the *Outputs* page, which also shows the state of every output:

![The Outputs page of the settings window: the list of outputs with their profile, resolution and state, and per output the choice of monitor and the NDI source](docs/images/outputs-screen.png)

## Remote control

| Control | Service | Slides |
|---|---|---|
| ![The remote app: the live text and the next text, large Previous and Next buttons, and Blank, Logo and Service below](docs/images/remote-control.png) | ![The remote app's service list with the live item marked](docs/images/remote-service.png) | ![The remote app's slide list of the live song with the live slide marked](docs/images/remote-slides.png) |
| Previous and next, with the live and the next text | The service, with the live item marked | The slides of an item, with the live slide marked |

*The remote app on an Android emulator, paired with the application in the first screenshot.*

The remote app talks to the computer over the local network (HTTPS and WebSocket with a pinned certificate). Pairing
is started on the computer: choose the role of the device (*Remote*, *Operator* or *Stage viewer*), and type the
code on the phone or scan the QR code. Both screens then show the same check code, and the phone gets access only
after the operator pressed *Allow*. A device can be revoked at any time.

![The Phones page of the settings window while pairing: a six-digit code and a QR code that expire, above the list of paired devices](docs/images/remote-pairing.png)

## Songs and themes

| Song editor | Themes |
|---|---|
| ![The Edit workspace with the song editor: the details of the song, its sections and their lines, with the Live column still in view](docs/images/song-editor.png) | ![The Edit workspace with the theme editor: text, layout and background settings with a preview of a slide](docs/images/themes.png) |

## A central library for the whole church

**PfC Central** is a separate small web server (Docker or an Azure Web App) where the shared songs, Bibles, themes
and media are kept and services are prepared in a browser, with accounts, roles and optional sign-in through an
identity provider. The application pulls the library in and keeps working without the network. It is new and has
not been used in a service yet: see [`docs/central-server.md`](docs/central-server.md). Other programs can use the
library through an [API](docs/api.md), and AI assistants through an [MCP server](docs/mcp-server.md) that you host yourself.

## Get it

Every change on `main` is published as a nightly pre-release on the
[Releases page](https://github.com/nielsverhoeven/PresenterForChurch/releases):

| File | For |
|---|---|
| `pfc-<version>-windows-x64-setup.exe` | The installer for Windows: Start menu entry, upgrade in place, optional firewall rules for the remote app and NDI |
| `pfc-<version>-windows-x64.zip` | The application for Windows without installing: unpack it and start `pfc-desktop.exe` |
| `pfc-<version>-linux-x64.zip` | The application for Linux: unpack it and start `pfc-desktop` |
| `pfc-remote-<version>.apk` | The remote app for Android, to install by hand |
| `pfc-central-<version>-docker-x64.tar.gz` | The central library server as a Docker image, for a machine without internet; otherwise use `ghcr.io/nielsverhoeven/pfc-central` ([how](docs/central-server.md#run-it-with-docker)) |
| `pfc-central-mcp-<version>-docker-x64.tar.gz` | The same for the MCP server, `ghcr.io/nielsverhoeven/pfc-central-mcp` ([how](docs/mcp-server.md)) |
| `SHA256SUMS.txt` | Checksums of the files above |

The packages of the application are self-contained (no .NET installation needed). The Windows installer is not code-signed yet
([Code signing policy](#code-signing-policy)), so Windows shows a warning before it runs. There is no build in the app stores; the iOS app is built from source with
Xcode.

For NDI output, install the free [NDI Tools](https://ndi.video/tools/): the NDI runtime is not part of Presenter for
Church and is not shipped with it. Without the runtime everything else works, and the status bar says that it is
missing.

[`docs/getting-started.md`](docs/getting-started.md) is the user guide: install, import songs and a Bible, build and
run a service, set up the outputs, pair a phone, and what to do when something does not work. To try the app with
invented demo content, start it with `--demo`.

From source, `tools/run-dev.sh` (Linux, macOS) or `tools\run-dev.ps1` (Windows) builds the engine and the gateway and
starts the app. This needs the .NET 10 SDK and a Rust toolchain; `CONTRIBUTING.md` describes the build layout.

## Status

Version 0.1 is the first working version. It is built and tested in CI on Windows and Linux. NDI has been checked
with a real receiver on a Windows PC: all three sources arrive, the Stream source is transparent outside the text,
and in two minutes of 1080p60 with alpha no frame was dropped once the receiver was connected (`logbook.md` has the
measurements). The remote app has paired with the application and paged through a service on an Android emulator;
it has not yet run on a real phone, and the iOS app has only been compiled. Presenter for Church is **not yet proven
in weekly use**; treat it as a preview.

Not in version 0.1, and next on the list:

- video and audio playback (still images work as a background);
- compositing on the GPU (0.1 renders on the CPU, which is enough for text slides);
- signed builds, and an installer for Linux;
- a choice of network card per NDI source;
- a hardware check tool for the production PC.

`design/v0.1-scope.md` lists exactly what 0.1 contains and where it is simpler than the design.

## How it is built

```
pfc-desktop (.NET, Avalonia)  ──  show logic · library (SQLite) · remote server (HTTPS, WebSocket)
      │ starts and supervises
      ├── pfc-engine (Rust)        draws the pixels for every output
      │       ├── screen window (audience)
      │       ├── frame rings in shared memory  ──►  Pfc.NdiGateway  ──►  NDI sources
      │       └── preview ring  ──►  the live panel in the app
      └── Pfc.NdiGateway (.NET NativeAOT), one process per NDI source
Pfc.Remote (.NET MAUI, Android and iOS)  ──  WebSocket  ──►  remote server
```

The application is written in C# on .NET 10. The part that has to be fast and steady, drawing and handing over the
frames, is a separate Rust program: the app tells it *what* is on screen, the engine makes the pixels (requirement
R0, efficiency and low latency). The engine and the NDI gateways run as their own processes, so a crash in one of
them does not take the show down.

## In this repository

| Folder / file | Contents |
|---|---|
| `src/` | The code: `native/` (engine, Rust), `dotnet/` (app, server, gateway, import), `mobile/` (remote app) |
| `schema/` | The contracts between the parts: engine protocol, shared-memory rings, remote protocol |
| `tests/`, `tools/` | Golden frames for the engine, and the build, run and CI scripts |
| `docs/getting-started.md` | User guide for version 0.1 |
| `docs/central-server.md`, `deploy/central/` | The central library server: running it, settings, sign-in, sync |
| `docs/api.md`, `docs/mcp-server.md` | The library API of the central server, and the MCP server for AI assistants |
| `docs/ai-tools.md` | Operating the desktop application with Claude and other AI tools |
| `docs/code-signing-policy.md`, `docs/privacy.md` | Who may sign a release and what is signed; what the application sends over the network |
| `docs/bible-downloads.md` | Free Bible translations that PfC can download, with the licence of each |
| `design/` | Product and UX design and build specs per building block |
| `requirements.md` | Requirements R0–R13 that everything is tested against |
| `decisions.md` | Decisions by Niels per session |
| `analysis/` | The target architecture (`target-architecture.md`) and the development environment (still open) |
| `plan/` | The build plan; `plan-v0.3.md` is current (build order) |
| `logbook.md` | What was done per session |
| `CONTRIBUTING.md` | Pull request rules, commit convention, versions and releases |
| `CLAUDE.md`, `START-HERE.md` | Project instructions for Claude, and setting the project up on another device |

Everything in this repository is in English. Some documents written before 21-12-2026 assume an earlier plan to
start from an existing open-source package. That plan was dropped (see `decisions.md`, 21-12-2026); those documents
are kept as they were written, as a record.

## Contributing and working agreements

- Changes go through pull requests with a Conventional Commits title; see [`CONTRIBUTING.md`](CONTRIBUTING.md).
- No passwords, licence keys, CCLI numbers, song lyrics, licensed Bible text or personal data in this repository.
- Working model: Niels decides what needs to happen, Claude builds it with agents, Niels reviews the result.
  Plans describe *what* and *in which order*, not hours, money or calendar.

## Support the project

Presenter for Church is free and stays free. If it is useful to you and you want to help with the costs of building
it, you can make a donation:

[![Donate via PayPal](https://img.shields.io/badge/Donate-PayPal-00457C?logo=paypal&logoColor=white)](https://paypal.me/nielsverhoeven93)

A donation is a gift: it does not buy support, features or a different licence.

## Code signing policy

The Windows files are not signed yet. The project is applying to the SignPath Foundation, which signs open-source software; once it is
accepted, this applies: free code signing provided by [SignPath.io](https://about.signpath.io), certificate by
[SignPath Foundation](https://signpath.org).

- Committers and reviewers: [nielsverhoeven](https://github.com/nielsverhoeven)
- Approvers: [nielsverhoeven](https://github.com/nielsverhoeven)
- Privacy policy: [`docs/privacy.md`](docs/privacy.md). There is no telemetry, and the project receives no data from the application.

What gets signed, and how a release is approved: [`docs/code-signing-policy.md`](docs/code-signing-policy.md).

## Licence

Presenter for Church is licensed under [GPL-3.0-only](LICENSE). The NDI gateway and the NDI interop code carry an
additional permission to link the NDI runtime (`LICENSES/LicenseRef-PfC-NDI-exception.txt`), and the remote protocol
contracts (`Pfc.Contracts`) are MIT. NDI® is a registered trademark of Vizrt NDI AB.
