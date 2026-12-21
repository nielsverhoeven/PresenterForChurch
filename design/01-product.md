# 01 — Product, users and workflows

## Goal

Presenter for Church (PfC) runs a regular church service: songs, Bible readings, announcements, media and
lower thirds to the audience, the stage and the stream, with as little delay as possible (R0) and without
the current (legacy) presentation system. On Sunday the operator should not have to think about the software.

## Users and roles

| Role | Who | Where | What they do |
|---|---|---|---|
| **Operator** | Volunteer from the tech team | Control desk, production PC | Prepare the service and run it live |
| **Preparer** | Operator or volunteer, during the week | Own laptop or the production PC | Turn the liturgy into a playlist, set up songs and readings |
| **Remote user** | Minister, reader, band leader or second operator | Phone or tablet (iOS or Android) in the auditorium | Next/previous slide, see what is live and what comes next |
| **Stage** | Minister, band | Stage screen (HDMI or NDI decoder) | Current and next text, clock, timer, message from the control desk |
| **Administrator** | Niels | Production PC | Outputs, NDI, themes, licences, updates |

Rights in the API follow these roles: *operator* (everything live), *remote* (navigate within the service, Blank and
Logo; new compared with target architecture §7), *stage-viewer* (read-only). See `04-remote-control.md`.

## Terms (as the operator sees them)

Established commercial presentation software is the reference for the terms (R1); the UI terms are given in parentheses where they differ from the
internal names.

| Term | Meaning |
|---|---|
| Library | All songs, Bibles, presentations and media |
| Service (*Playlist*) | Ordered list of items for one service; can come from a template |
| Item | One song (with arrangement), reading, presentation, media file, announcement or lower third in the service |
| Slide | One image of an item (e.g. verse 1 lines 1–4) |
| Arrangement | Order of sections (V1 R V2 R B R) per item in the service |
| Theme | Text styling: font, colour, position, background |
| Output profile | Which layers an output shows; definitions in `03-outputs-and-ndi.md` |
| Output (*Screen*) | Physical screen or NDI source |
| Layer | See the layer list in `05-system.md` |
| Blank / clear | *Blank* (black on all audience outputs), *Clear* per layer, *Logo* |

## Core workflows

### W1 — Prepare a service (during the week)

1. New service from the template "Sunday service" (fixed items: welcome slide, announcements, closing).
2. Search songs by title, first line or number (`Ps 42`, `Song 123`, `Hymn 413`) and add them; adjust the arrangement
   per item (pick verses, order).
3. Add readings: `Joh 3:16-21` in NBV21, optionally next to a second translation.
4. Add media and announcements (images, video).
5. Check: step through all slides in the slide grid; CCLI details visible per song.
6. Save; the service is ready on the production PC.

### W2 — Run a service (Sunday)

1. Start the app: outputs come up on their own (screens and NDI sources), status bar green.
2. Open the service; background or logo live.
3. Per item: pick the item, click a slide or step through with space/arrows; the slide goes live immediately.
4. The remote user pages along from their phone; the operator sees in the app who is connected.
5. Unexpected change: insert a song or skip a verse without anything jumping live.
6. Emergency: *Blank* or *Logo* with one key; if the engine crashes the last image stays up and is back within 2 s
   (L15).
7. Afterwards: CCLI usage is logged automatically.

### W3 — Set up (one-off, administrator)

Link outputs to monitors and NDI names, choose the NIC per NDI group, create themes, load Bibles and the
legacy import, pair remote devices.

## MVP scope

**In the MVP:** W1–W3; songs, Bibles (NBV21, HSV, Statenvertaling, English), images, video, lower thirds,
announcements; Audience, Stream and Stage outputs via HDMI and NDI; remote control for iOS and Android;
legacy import; CCLI registration and report; UI in English, Dutch, German and French; Windows in production, macOS and Linux
smoke-tested.

**Not in the MVP:** camera inputs and multiview, DeckLink/SDI, 4K production, free-form slide, output profile and stage editor
(fixed templates suffice), PowerPoint rendering (BP38), a desktop remote (macOS/Windows), OMT, SongSelect API.
