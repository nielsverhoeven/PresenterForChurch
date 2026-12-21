# Requirements for Presenter for Church

Status: established by Niels on 2026-11-03 (session with Claude), sharpened the same day
(R0, R9). Codes R0–R13 are used in all analyses.

| Code | Requirement | Explanation |
|---|---|---|
| R0 | Efficiency and low latency matter most | Guiding principle above all other requirements: frames without stutter, minimal delay from cue to screen and to NDI, economical with CPU and GPU. Technology choices are tested against this. |
| R1 | Inspired by established commercial presentation software | Way of working and concepts (library, playlists, presentations, slides, output profiles, themes, stage) as a reference; not a one-to-one copy. |
| R2 | CCLI integration | SongSelect import of song lyrics and reporting of usage under the congregation's CCLI licence. |
| R3 | Multiple screens via NDI | Publish multiple NDI sources on the network at the same time. |
| R4 | Multiple screens via hardware outputs | Multiple physical outputs (GPU outputs, possibly SDI/DeckLink). |
| R5 | Screens with different purposes | Song lyrics (audience), camera (video input), stage (podium: notes, clock, next slide), control (director/multiview). |
| R6 | Choice of network adapter for NDI | Configurable which NIC the NDI signal leaves through. |
| R7 | Resolutions up to 4K | 3840×2160 per output. |
| R8 | Bibles in multiple languages | Adding Bible translations (NL, EN, …) in common formats. |
| R9 | Codebase in .NET / C#, with a native hot path where needed | C# is the main language for application, UI, server and mobile. Rust and C++ are allowed for components where R0 demands it (render core, video decode, NDI/SDI output), behind a narrow, stable boundary. Only .NET plus Rust/C++ in the end product. |
| R10 | Mobile app (.NET MAUI) | Remote control on tablets and phones. |
| R11 | Moving and static images | Video, animations and stills as background and media. |
| R12 | Hardware acceleration | Decode/encode/render on NVIDIA, Intel and AMD. |
| R13 | Replacement of the legacy presentation system (implicit) | Import of the legacy database (songs, schedules), Dutch UI, lower thirds; lose nothing that the legacy system does now. |

Constraints:

- Budget is limited; the congregation builds (partly) itself, with AI support; about 20 hours per week (decision BP3).
- The legacy presentation system is out of support; established commercial presentation software is the functional reference.
- Platforms: Windows, macOS and Linux were originally required (to be re-examined, see the note below).
- The code is open source under GPL-3.0.

Note (21-12-2026): an earlier plan to start from an existing open-source package was dropped (`decisions.md`,
21-12-2026). The last two constraints came from that plan and are to be re-examined: the licence stays
GPL-3.0-only (BP29), but no longer because PfC derives from other code, and the platform list is open.
