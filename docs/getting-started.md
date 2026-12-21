<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Getting started with Presenter for Church 0.1

Version 0.1 runs a service from a slide grid, sends the picture to a screen and over the network via NDI, and lets a
phone page through the slides. This guide describes what the app does today.

## 1. Install

1. **NDI runtime (needed for NDI output).** Install *NDI Tools* (free) from <https://ndi.video/tools/>. The runtime is
   not part of Presenter for Church. Without it everything else works (screen, previews, remote); the status bar shows
   "NDI runtime missing" in orange and nothing is sent over the network.
2. **Windows:** run `pfc-<version>-windows-x64-setup.exe` from the release page. It installs for all users by
   default (you may choose *only for me*), adds a Start menu entry, and with the firewall option (all-users install
   only) allows the app, the remote server and NDI output on private and domain networks, so the questions in step 3
   do not appear. A newer installer upgrades the installation in place; uninstalling keeps your library. The
   installer is not code-signed yet: SmartScreen shows "Windows protected your PC", choose *More info* → *Run anyway*.
   **Without installing**, or **on Linux:** unpack `pfc-<version>-windows-x64.zip` (or `linux-x64`) into a folder, for
   example `C:\PresenterForChurch`. The engine (`pfc-engine`) and the gateway (`Pfc.NdiGateway`) must stay next to
   `pfc-desktop`.
   On Linux the audience screen needs the X11 keyboard library (`libxkbcommon-x11-0` on Debian and Ubuntu); without
   it the engine reports the screen output as failed and the other outputs keep working.
3. Start *Presenter for Church* from the Start menu, or `pfc-desktop` (`pfc-desktop.exe`) from the folder. Without the
   installer's firewall option, Windows asks once whether the remote server may use the private
   network: allow it, otherwise phones cannot connect. It asks the same for `Pfc.NdiGateway`: allow that too, otherwise
   other computers cannot receive the NDI sources. Windows remembers the answer per folder, so keep the app in one place.

From source: `tools/run-dev.sh` (Linux/macOS) or `tools\run-dev.ps1` (Windows) builds the engine and the gateway and
starts the app. Useful options: `--library <file.db>`, `--demo` (invented demo songs, Bible and service), `--no-engine`
(operator UI only), `--bind <ip>` and `--port <n>` (remote server), `--audience-windowed` (audience screen as a normal
window while testing).

## 2. Your library

The library is one file, `library.db`, in `%APPDATA%\PresenterForChurch` (`~/.config/PresenterForChurch` on Linux).
Use `--library` to choose another one. Back it up by copying it while the app is closed.

**Import songs from the legacy system** with the command-line tool (the data folder is opened read-only):

    pfc-import --legacy-data <folder with Songs.db and SongWords.db> --library <library.db> --report report.md
    pfc-import --legacy-data <folder> --dry-run          # read and report only

The data folder may also be any folder above it: the newest data folder outside backup folders is found by itself.
Add `--schedules <folder or file>` to import the legacy schedules as services as well: songs link to the imported songs,
readings become Bible passages when you have loaded that translation (otherwise text slides), and pictures are copied
into a `media` folder next to the library (`--media-dir` to choose another). Videos and slide-show documents are not
imported; the report lists them. Running the import again replaces what an earlier import made and leaves services
you made yourself alone.

Close the app first, or import into a copy. The report lists titles and reasons, never lyrics. The same import is
available in the app under *Settings → Import songs from the legacy system*, with a check box for the services.
Schedules in a cloud-synced folder are downloaded when they are read, so choose a subfolder if there are many.

**Load a Bible.** *Settings → Import a Bible*: choose a Zefania XML file, enter a translation id (for example `NBV`),
optionally name and language. You need a licence for the translation; none is included.

**Download a free Bible.** Translations in the public domain or under a free Creative Commons licence can be downloaded
with the console tool `pfc-bibles` (with the app closed):

    pfc-bibles list --language nl
    pfc-bibles install SV KJV --library <library.db>

[`bible-downloads.md`](bible-downloads.md) lists the translations with their licences.

**CCLI.** Enter the licence number in *Settings*; it is printed in the footer of song slides. Every song that goes
live is logged, and *Settings → CCLI report* exports the usage as CSV.

**Songs from CCLI SongSelect.** Menu → *Import from SongSelect* opens SongSelect in a browser inside the app. You
need your church's SongSelect subscription.

1. Sign in, search the song and open its *Lyrics* page.
2. Press SongSelect's own download button. The song appears in the list on the right, with its authors, copyright and
   CCLI song number.
3. Press **Import**. With *Also add to the open service* ticked it goes into the service at once.

The app only reads the file you download; it does not read the pages and does not know your password. If the
built-in browser does not work on your computer, press *Open in my own browser* and download there: the app watches
your download folder (change it with *Download folder…*). *Open a file…* and *Paste copied lyrics* take a file you
saved elsewhere or the text of SongSelect's copy button. A song that is already in the library is replaced, and keeps
its place in your services. Every download counts towards the limit of your subscription.

## 3. Build and run a service

1. Create or open a service from the service button at the top left.
2. Add items from the library panel: a song (search with Ctrl+F; songbook numbers such as `Ps 42` work), a Bible passage
   (Bible tab: translation and reference such as `Joh 3:16-21`), or free text slides (Text tab).
3. Click an item to see its slides in the grid. Click a slide to put it live.

| Key | Action |
|---|---|
| Right, Space, Page Down / Left, Page Up | Next / previous slide |
| Down / Up | Next / previous item |
| F1 / F2 | Blank / Logo |
| F3 / F4 | Clear text / Clear all |
| Ctrl+L | Lower third (name and role) |
| Ctrl+M | Stage message |
| Ctrl+F | Search songs |
| 1–9 / R / B | Jump to verse n / the chorus / the bridge of the live song |

Themes (font, colours, margins, background image) are under the menu at the top right → *Themes*.

## 4. Outputs

Menu → *Outputs*. Version 0.1 has three outputs, all driven from the same show:

| Output | What | Format |
|---|---|---|
| Audience | All layers; optional full-screen window on a monitor, and the NDI source `PfC Audience` | 1080p |
| Stream | Text only on a transparent background (alpha), NDI source `PfC Stream`, for overlaying on a camera | 1080p60 |
| Stage | Current and next text and the clock, NDI source `PfC Stage` | 1080p |

- The **audience screen** is switched on or off here, and placed on a monitor. The number in front of the monitor is its
  position in the engine's monitor list (0 = first). If the picture appears on the wrong screen, choose another entry
  and press *Apply*.
- **NDI source names** can be changed; *Apply* restarts the gateways. Receivers see `<computer name> (<source name>)`.
- Status colours in the status bar and on this screen: **green** sending with at least one receiver, **grey** no
  receiver (or off), **orange** starting, restarting or NDI runtime missing, **red** failed. A source without a receiver
  costs no encoding work.
- Transition (cut or fade) and the logo image (shown by F2) are set here too.
- If the engine program stops, it is restarted at once and the last picture comes back; NDI receivers keep seeing the last
  frame meanwhile.

The three small pictures in the Live panel are the previews of these outputs (the Stream preview shows a checkerboard
behind the transparent parts).

## 5. Pair a phone

1. Menu → *Remote devices*, choose the role (Remote = next/previous, blank, logo; Operator; Stage viewer = read only),
   press *Pair a device*. A six-digit code and a QR code appear for two minutes.
2. In the remote app choose *Pair* and type the code or scan the QR code. Phone and computer must be on the same
   network. The server listens on the first active network card; the address is shown on the Remote devices screen, and
   can be set with `--bind <ip>` / `--port <n>` (stored in the library settings `remote.bind_address`, `remote.port`).
3. **Confirm on the computer.** A bar at the top of the main window asks "Allow <device> …?". Only after *Allow* does
   the phone get access. No answer within a minute means *Deny*.
4. The phone now shows the service, the live slide and the next one, and has previous/next, Blank and Logo. Revoke a
   device on the same screen.

The connection is HTTPS/WSS with a pinned certificate; tokens are stored as hashes. The server never listens on all
interfaces by default.

## 6. Without a window: `pfc-host`

    pfc-host --demo --bind <your-ip>             # demo service, pairing code printed in the console
    pfc-host --library <library.db> --screen     # real library, also open the audience screen

`pfc-host` asks on the console before it accepts a new device (`--approve-all` skips that for tests). Run
`pfc-host --help` for all options.

## Troubleshooting

| Symptom | Cause and remedy |
|---|---|
| "NDI runtime missing" | Install NDI Tools (section 1) and restart the app |
| Red outputs, "pfc-engine not found" | `pfc-engine` is not next to the app; reinstall, or set `PFC_ENGINE_BIN` |
| Phone cannot connect | Same network? Firewall allows the app? Check the address on the Remote devices screen; "port in use" is shown there as well |
| "No network connection" on the Remote devices screen | Connect the computer to the network; the server starts by itself |
| Audience screen on the wrong monitor | Outputs → choose another monitor number → Apply |
