# 03 — Outputs and NDI

*Hard requirement (D2, Niels 2026-12-21): the presentation output goes over the network via NDI. Technology and
rationale: `analysis/target-architecture.md` §2.5, §5.1–5.4 and norms L3, L4, L10, L11, L13.*

## Terms

- **Composite**: one rendered image per *output profile* (Audience, Stream, Stage). Several outputs can show the same
  composite, each with its own resolution and frame rate.
- **Output**: a physical screen (HDMI/DisplayPort) or an **NDI source**. An output refers to one output profile.
- **NDI group**: all NDI sources that go through the same network card (NIC); one `Pfc.NdiGateway` process runs per
  group.

## Output profiles (single definition)

| Output profile | Layers | Background |
|---|---|---|
| Audience | All layers | Background colour or media |
| Stream | Slide (text), lower third, announcement, message; no background colour, media or overlay | Transparent (alpha) |
| Stage | Stage layout instead of Slide: current and next text, clock, timer, stage message (2–3 fixed layouts) | Black |

## Outputs in the MVP (pilot site)

| Output | Output profile | Type | Format | Receiver |
|---|---|---|---|---|
| Audience HDMI | Audience | Screen (master, timing source) | 1080p60 | Projector/screen on the production PC |
| `PFC Audience` | Audience | NDI | 1080p30, UYVY | NDI→HDMI decoders in the church |
| `PFC Stream` | Stream | NDI | 1080p60, UYVA (alpha) | Stream PC overlays the text on the camera itself (D6) |
| `PFC Stage` | Stage (stage layout) | NDI and/or HDMI | 1080p30 | Stage screen |

Names are configurable; PfC enforces unique names per machine. The NDI source name becomes `<pc-name> (PFC Audience)`,
as NDI itself does it. Frame rates are rational (60/1, 30/1, 60000/1001 …); 50p and 25p are supported.

**Every output has both ways out (D24).** Audience, Stream and Stage each have a switch and a monitor for a local screen, and a
switch and a name for an NDI source; both can be on. By default all three go over NDI and none to a screen. A screen never opens
without a chosen monitor. A monitor shows one output: the operator interface refuses a second one before it is sent, and the engine
reports `FAILED` for it (the output that is already open keeps the monitor). The stream is opaque black on a screen, because a screen has no
alpha.

## Behaviour the operator sees

1. **Always on.** NDI sources start with the app, even without an open service (then black or logo). A receiver never
   has to reconnect after an engine restart: the gateway keeps sending the last frame (L15).
2. **Status per source** in the status bar and on the Outputs screen: green (sending, ≥ 1 receiver), grey (sending, no
   receiver), orange (frames late or discovery server unreachable), red (gateway stopped; restarted automatically).
3. **No receiver, no work.** A source without a receiver is not encoded (feedback via the ring header); the composite
   is still maintained so that it is ready immediately.
4. **A still image** is resent at the frame rate of the source, so that decoders do not fall to black.

## Settings (Outputs screen)

| Setting | Per | Remark |
|---|---|---|
| Screen on or off, monitor | Output profile | Off until a monitor is chosen; one output per monitor |
| NDI on or off | Output profile | On by default; switching one source leaves the others running |
| Name | NDI source | Unique on the machine |
| Song lines at a time | Output profile | As the theme (default), 1 to 12, or the whole section; see below |
| Output profile | Output | Audience, Stream, Stage, or own output profile from a template |
| Resolution, frame rate | Output | Up to 3840×2160 (R7; 4K production after the MVP) |
| Format | NDI source | Normal (UYVY), with alpha (UYVA), fill+key (two sources) |
| Network card | NDI group | List of NICs with name and subnet; default "all" (R6) |
| Discovery server | NDI group | Address; empty = mDNS. Mandatory at the pilot site (all decoders are on it) |
| NDI groups (NDI "groups") | NDI source | Optional, for visibility |
| Send audio | NDI source | Off in the MVP; on as soon as media audio exists (B06) |

Settings are stored per machine in SQLite. Addresses and names of the church are **not** in the repo; an example
configuration uses `discovery.example`.

### Song lines at a time

A song is stored as its lyrics are: one section per verse, chorus or bridge, however long. Each output profile shows a
number of lines of it at a time (D18).

- **The output with the fewest lines decides the clicks.** A section is divided over the least number of clicks that this
  number allows, evenly filled. One click is one slide in the grid and on the phones.
- **The other outputs show whole clicks.** They show as many whole clicks as fit in their number and keep that text until
  a click leaves it. With 4 lines on the stage and 2 on the stream, every second click changes the stage. The stage's "next"
  is what comes after its whole block.
- **Uneven sections.** 7 lines with 2 and 4: the stream shows 2, 2, 2, 1 and the stage 4, 3. A block never runs into the next
  section. When the numbers do not fit in each other, the larger output shows fewer lines rather than half a click: with 2 and
  3 the output set to 3 shows 2.
- A change applies from the next click; what is live stays. The next slide then repeats lines where needed, and never skips one. Bible readings and text items are not divided this way.
- The setting is per computer, because the outputs are.

`Pfc.Domain.SongDivision` holds the rule. The scene has one slide for the audience and, only when it differs, one for the
stream (`Scene.stream_slide`); the stage text is in the stage part.

## Technology in brief

```
pfc-engine (Rust)                         Pfc.NdiGateway (C# NativeAOT), one per NIC
  composite per output profile (wgpu)                 send thread per source
  → scale + colour per output               ← woken by slot event
  → GPU: RGBA → UYVY/UYVA (compute)         NDIlib_send_send_video_async_v2 straight from the slot
  → async readback in ring of 3 slots       timecode from the engine's rational grid
  → shared memory (shm, contract v1) ─►     clock_video = false (engine paces)
```

- The NDI runtime never loads into the engine process; the launcher points `NDI_CONFIG_DIR` of each gateway to its own
  folder with `ndi.adapters.allowed` and the discovery server, before `NDIlib_initialize`.
- The NDI runtime is not shipped; the installer checks that it is present and otherwise points to the official
  download.
- No code from other presentation packages (D8); the basis is Niels' own earlier NDI interop code (separate project), converted to
  `LibraryImport`.
- Alpha in UYVA: whether it is premultiplied or straight, and the range, are recorded in `schema/shm/v1.md`, checked
  against the NDI SDK documentation (B05; V-NDI-4).
- NDI receiving (camera as a layer) is already in the gateway but is only shown in the UI after the MVP.

## Norms (from the target architecture, 60p, 1080p)

| Norm | Value |
|---|---|
| cue → start of NDI send (L3) | p50 ≤ 15 ms, p99 ≤ 35 ms |
| cue → NDI receiver on the same LAN (L4) | p95 ≤ 3 frames, p99 ≤ 4 frames |
| Timecode (L10a) | 0 deviation from the grid |
| Send jitter (L10b) | σ ≤ 2 ms, max ≤ 4 ms |
| Drops/duplicate frames (L11) | 0 in 4 hours; deliberate 60↔30 conversion counted separately |
| CPU of all gateways together (L13) | ≤ 25 % on the reference PC |

## Failure behaviour

| Situation | Behaviour |
|---|---|
| Gateway crashes | Launcher restarts it ≤ 1 s; source reappears under the same name; status bar reports it |
| Engine crashes | If no new slot arrives within 1.5 periods, the gateway paces itself at the rational frame rate, repeats the last frame and continues the timecode, until the engine is back (≤ 2 s) |
| NIC disappears (cable pulled) | Source stays in the list, status orange; recovers by itself when the NIC returns |
| Discovery server unreachable | Status red: the source is invisible to receivers that use only the server. Whether there is a fallback to mDNS is verified in S1 |
| NDI runtime missing | App does start (HDMI works), the Outputs screen shows a clear message with the download link |
