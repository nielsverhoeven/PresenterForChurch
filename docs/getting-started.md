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
imported; the report lists them. Running the import again replaces what an earlier import made, including changes you made
to those songs since, and leaves services you made yourself alone. Songs that were imported with a version from before
22 December 2026 can have verses in pieces; importing them again makes them whole.

Close the app first, or import into a copy. The report lists titles and reasons, never lyrics. The same import is
available in the app under *File → Import → Songs and services* (the Import page of Settings), with *Also import services*.
The import goes on when you close the window; the result then shows at the bottom of the main window.
Schedules in a cloud-synced folder are downloaded when they are read, so choose a subfolder if there are many.

**Load a Bible from a file.** *File → Import → Bible from a file*: choose a Zefania XML file, enter a translation id (for
example `NBV`), optionally name and language. You need a licence for the translation; none is included.

**Download a free Bible.** *File → Import → Download free Bibles* lists translations in the public domain or under a free
Creative Commons licence, grouped by language, with size and licence. Download one, or tick several and download them
together. The same can be done with the console tool `pfc-bibles` (with the app closed):

    pfc-bibles list --language nl
    pfc-bibles install SV KJV --library <library.db>

[`bible-downloads.md`](bible-downloads.md) lists the translations with their licences.

**CCLI.** Enter the licence number in *Settings → CCLI*; it is printed in the footer of song slides. Every song that goes
live is logged, and the same page exports the usage report as CSV (*File → Export usage report* opens it).

**Songs from CCLI SongSelect.** *File → Import → Songs from SongSelect* opens SongSelect in a browser inside the app. You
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

**The window.** At the top the menu bar (press *Alt* to use it with the keyboard) and the tool bar. The tool bar has
*Search* and *Themes*, the three workspaces **Show**, **Edit** and **Bible**, and on the right **Audience**, **NDI** and
**Phones**, each with a coloured dot. On the left the source panel, in the middle the workspace, on the right the Live
column, which stays visible in every workspace.

**Services.** The top of the source panel lists your services, newest first. Choose one to open it; *+* (or Ctrl+N) makes a
new one. Opening a service never changes what is on screen. When you go back to a service you were running, *next* carries
on where you left it.

**Library.** Below the services: all songs, one entry per songbook, texts and pictures. The list underneath shows the
contents of what you chose, with a filter field at the bottom (Ctrl+F searches all songs; songbook numbers such as `Ps 42`
work). Add a song by double click, Enter or dragging it onto a service. The *+* above the items of a service adds a song,
text, picture or Bible passage.

**Pictures.** Drag one or more pictures (PNG, JPG, WebP) from a folder into the window: onto the items of a service (a line
shows where they land), onto another service in the list, or onto the slides (end of the open service). Nothing goes live by
that. The application keeps its own copy in the folder `media` next to the library, so the original may be moved or deleted;
a picture that you change afterwards has to be added again.

**Changing the order.** Drag items, or press Alt+Up / Alt+Down. Right click for more. *Delete* removes an item (or a
service) without asking. A bar with **Undo** shows for ten seconds.

**Running it.** Click an item to see its slides, then click a slide to put it live. The live slide has a red ring and the
word LIVE. Right click a slide for more choices. The slides can be shown as a grid, as text or as a list (*View* menu), and
the bar of coloured chips above them sets the order of the sections of a song.

**Live column.** One picture with tabs *Audience*, *Stream* and *Stage* (double click shows all three). The buttons beside
it show what is on screen (text, name and role, notice, message); click one to clear it. Below are *Blank*, *Logo*, *Clear
text* and *Clear all*, and tabs to type a stage message, a name and role, a notice or a message. Enter shows the text, Esc
gives the keys back to the slides.

**Preview mode** (*Live* menu, or *Settings → General*): a click puts a slide in preview, and *Take* (Ctrl+Enter) puts it
live.

**Song lines per output.** *Settings → Outputs* has the number of song lines that the audience, the stream and the stage show
at a time, for example 4 on the stage and 2 on the stream. The output with the fewest lines decides when you click; the
others keep their text until all of it has been sung. Numbers that fit in each other (2 and 4) work best. *As the theme*
uses the number of lines of the theme.

### Editing songs and themes (Edit workspace)

Press Ctrl+E for the song of the selected item, or choose *File → New song*. The workspace shows the sections, the whole
lyrics as one text, the slides that result, and the song's details (title, authors, copyright, numbers, arrangements).
You can paste a whole song:

- A blank line starts a new section.
- A heading line names it: `Verse 2`, `Chorus`, `Bridge`, `Refrein:`, `(Chorus)`, `[Bridge]`, `V2` or `2.`. The names work
  in English, Dutch, German and French. Any other name in square brackets, such as `[Tag]`, is a section of its own.
- Without a heading, a new block of text is the next verse.
- A section that appears again is not doubled. A bar offers to keep that order as an arrangement.
- If a line of the lyrics looks like a heading, start it with `\`. The backslash is not shown on the slide.

Save with the button or Ctrl+S. Editing a song that is live does not change the screen until you go to a slide again. While
you are in this workspace the keys do not page the slides; F1 to F4 still work.

**Themes.** The *Themes* button shows a picture of each theme that suits the selected item; click one to use it.
*Edit themes* opens the theme editor in the Edit workspace.

- *New theme* offers ready-made layouts for songs, Bible texts and presentations. *Made for* on the *Theme* page says
  which of these a theme belongs to, and the button below it makes it the default for that kind.
- A theme consists of blocks. Drag a block to move it, drag a handle to resize it, or type its place and size on the
  *Block* page. Blocks are pulled to the middle, the edges and to each other; hold Alt to switch that off. Shift moves
  straight or keeps the proportions, the arrow keys move one pixel (with Shift ten), Escape cancels a drag.
- *Add block* offers what the kind can show: for a song the title, authors and copyright, for a Bible text the
  reference and the translation, for a presentation the title and subtitle, and always a text of your own, a coloured
  box, a picture and the slide number.
- The list of blocks has the front one on top. The eye hides a block, the lock keeps it in place on the canvas.
- Ctrl+Z and Ctrl+Y undo and redo, Ctrl+D copies a block, Delete removes it, Ctrl+S saves.
- *Long text* fills the sample with more text, to see whether it still fits.
- With a central library, a picture in a block goes along with the theme. The web pages have the same theme editor.

In a **text item** a first line that starts with `# ` is the title of the slide, and a second line that starts with `## `
its subtitle. A theme for presentations puts them in their own blocks, and can have a separate layout for slides with only
a title.

### Bible passages (Bible workspace)

Press Ctrl+3. Choose a translation and type a reference such as `Joh 3:16-21`, then press Enter. Or click a book, a chapter
and a verse (Shift+click selects a range). *Add to service* puts the passage at the end of the service. *Show now* puts it
after the live item and shows it at once. A passage has at most 200 verses. Without a Bible in the library the workspace
offers to import one or to download a free one.

## 4. Outputs

Open *Settings* (*File → Settings* or Ctrl+,) and choose **Outputs**, or use the *Outputs* menu. Version 0.1 has three
outputs, all driven from the same show:

| Output | What | Format |
|---|---|---|
| Audience | All layers, for the room | NDI source `PfC Audience`, 1080p |
| Stream | Text only, for overlaying on a camera. Over NDI the background is transparent (alpha); on a screen it is black | NDI source `PfC Stream`, 1080p60 |
| Stage | Current and next text and the clock | NDI source `PfC Stage`, 1080p |

Each of the three goes **to a screen** of this computer (a monitor or projector, for example over HDMI), **over NDI**, or
both. At first all three go over NDI and none to a screen. A screen that is switched on fills its monitor in the monitor's own
resolution.

- A **screen** is off until you choose a monitor for it. The number in front of a monitor is its position in the
  engine's monitor list (0 = first). Choose the monitor, switch the screen on and press **Apply**. Changes on this page
  wait for *Apply*; other settings work at once.
- The buttons **Audience**, **Stream** and **Stage** at the right of the tool bar show with a dot what each output does. A click
  opens its screen and its NDI source, each with its state and a button to switch it on or off. Switching one output never
  interrupts another.
- **A monitor shows one output.** When two outputs that are on use the same monitor, the page says so and *Apply* sends nothing
  until you chose another monitor or switched one of them off.
- **If the monitor of an output is unplugged**, its picture does not move to another screen. The window closes, the
  output is shown as failed, and it opens again by itself when the monitor is back; you do not have to switch it on
  again. PfC remembers the monitor by its position, its size and its name, and also which other monitors were connected
  when you chose it. The output only opens while all of those are still there, so that your own screen is not
  taken for the projector when it moves to the projector's place. The list of monitors on this page follows what is
  plugged in. If a monitor's resolution or position has changed, or you work with fewer monitors than before, choose the
  monitor again. A monitor chosen in an earlier version shows a button to confirm it once.
  This holds for *all* monitors: unplugging the stage monitor also closes the audience window when both were connected at the
  moment you chose. Choose the monitor of the audience again to work without the stage monitor.
- **NDI source names** can be changed; *Apply* restarts only the source that changed. Receivers see `<computer name> (<source name>)`.
- Status colours in the status bar and on this page: **green** sending with at least one receiver, **grey** no receiver (or
  off), **orange** starting, restarting or NDI runtime missing, **red** failed. A source without a receiver costs no
  encoding work.
- The transition (cut or fade) and the logo image (shown by F2) are on the page **Slides**.
- If the engine program stops, it is restarted at once and the last picture comes back; NDI receivers keep seeing the last
  frame meanwhile.

The picture in the Live column is the preview of these outputs (the Stream preview shows a checkerboard behind the
transparent parts).

## 5. Pair a phone

1. Open *Settings → Phones* (or *Outputs → Phones*), choose the role (Remote = next/previous, blank, logo; Operator; Stage
   viewer = read only), and press *Pair a device*. A six-digit code and a QR code appear for two minutes.
2. In the remote app choose *Pair* and type the code or scan the QR code. Phone and computer must be on the same network.
   The server listens on the first active network card; the address is shown on the Phones page, and can be set with
   `--bind <ip>` / `--port <n>` (stored in the library settings `remote.bind_address`, `remote.port`).
3. **Confirm on the computer.** A bar at the top of the main window asks "Allow <device> …?". Only after *Allow* does the
   phone get access. No answer within a minute means *Deny*.
4. The phone now shows the service, the live slide and the next one, and has previous/next, Blank and Logo. Revoke a device
   on the same page.

The connection is HTTPS/WSS with a pinned certificate; tokens are stored as hashes. The server never listens on all
interfaces by default.

## Claude and other AI tools

An AI tool on the same computer can look things up, prepare services and, when you allow that apart, operate the screens. It is off
until you switch it on in *Settings → AI tools*; see [`ai-tools.md`](ai-tools.md).

## Shortcuts

*Help → Shortcuts* shows the shortcuts in the app.

| Keys | Action |
|---|---|
| Right, Space, Page Down | Next slide |
| Left, Page Up | Previous slide |
| Down / Up | Next / previous item (without putting it live) |
| 1–9 / R / B | Jump to verse n / the chorus / the bridge, and put it live |
| F1 / F2 | Blank / Logo |
| F3 / F4 | Clear text / Clear all |
| Ctrl+L / Ctrl+M | Name and role / stage message |
| Ctrl+Enter | Take (preview mode) |
| Ctrl+N | New service |
| Ctrl+F | Search songs |
| Ctrl+E | Edit this song |
| Ctrl+S | Save the song (Edit workspace) |
| Ctrl+1 / Ctrl+2 / Ctrl+3 | Show / Edit / Bible workspace |
| Ctrl+, | Settings |
| Alt+Up / Alt+Down | Move the item (in the list of the service) |
| Delete | Remove the item (in the list of the service) |
| Alt | Open the menu bar |
| Esc | Close a window; leave a message field |

The paging keys, numbers, R and B do nothing while you are typing or a menu is open. F1 to F4 always work. A presenter
remote (clicker) sends Page Up and Page Down.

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
| Phone cannot connect | Same network? Firewall allows the app? Check the address on *Settings → Phones*; "port in use" is shown there as well |
| "No network connection" on the Phones page | Connect the computer to the network; the server starts by itself |
| An AI tool says that the application does not answer | Start the application and switch on *Settings → AI tools → Allow AI tools* |
| An output on the wrong monitor | *Settings → Outputs* → choose another monitor → *Apply* |
| A screen stays off after a change of cables or resolution | *Settings → Outputs* → choose the monitor again → *Apply* |
