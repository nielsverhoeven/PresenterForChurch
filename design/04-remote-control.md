# 04 — Remote control (iOS and Android)

*Hard requirement (D3, Niels 2026-12-21): with an app on iOS and Android, go to the next and previous slide, like with
the remote of the legacy system ("macOS" in the first message was a typo). Route (D4): one .NET MAUI app, `Pfc.Remote`, for
iPhone/iPad and Android phone/tablet. Scope (D7): "browse plus service".*

## What the app does (MVP)

| Function | Android | iOS / iPadOS |
|---|---|---|
| Previous / next slide (large buttons, half the screen each) | yes | yes |
| Current and next slide as text, plus item title | yes | yes |
| Service: list of items, pick an item (puts the first slide live) | yes | yes |
| Slides of the item as a text list, tap = live | yes | yes |
| Blank and Logo | yes | yes |
| Connection status and who else is connected | yes | yes |
| Hardware buttons: volume up/down = previous/next (configurable, only with the app in the foreground) | yes | — (App Store guideline 2.5.9 forbids changing the behaviour of the volume buttons) |
| Bluetooth presenter and keyboard (arrows, PageUp/PageDown) | yes | yes (`UIKeyCommand`) |
| Control without opening the app | notification with buttons (foreground service) | — |
| Screen stays on while connected | yes | yes |
| Haptic feedback on a successful action | yes | yes |

Later (after the MVP): slide thumbnails, stage message, timers, lower thirds, and on iOS a Live Activity (requires a
native Swift extension with ActivityKit next to the MAUI app).

## Screens

```
 Pairing             Control (phone, portrait)          Service
┌────────────┐      ┌──────────────────────────┐       ┌──────────────────┐
│ Find PfC   │      │ Ps 42 · V1  ● Live       │       │ 1 Welcome        │
│ ○ Desk PC  │     │ "(slide text, line 1)"   │       │ 2 Ps 42      ●   │
│            │      │ Next: V1b                │       │ 3 Reading        │
│ Code: ____ │      ├──────────────────────────┤       │ 4 Song 123        │
│ [Scan QR]  │      │         PREVIOUS         │       │ 5 Announcements  │
└────────────┘      ├──────────────────────────┤       └──────────────────┘
                    │                          │
                    │          NEXT            │
                    │                          │
                    ├──────────────────────────┤
                    │ [Blank] [Logo] [Service] │
                    └──────────────────────────┘
```

On a tablet (iPad, Android) in landscape, control and service are shown side by side.

## Connecting and security

1. **Discovery.** PfC advertises itself via mDNS as `_pfc._tcp` with the machine name (Windows:
   `DnsServiceRegister`; inbound UDP 5353). The app searches with `NWBrowser` (iOS, after the local-network
   permission) and `NsdManager` (Android). Entering an address manually is always possible, also if the iOS
   permission was denied.
2. **Pairing.** The operator opens *Remote devices* and sees a 6-digit code and a QR code (address, port, SPKI hash of
   the certificate). The app scans or types the code. For a typed code the server proves its key with an HMAC over the
   SPKI keyed with the code, so pinning happens in that case too (no *trust on first use*). PfC returns a **token per
   device** with a role. The code expires after 2 minutes, works once, and after 5 wrong attempts per minute pairing
   is blocked for 1 minute.
3. **Roles.** *remote* (default: navigate, Blank/Logo), *operator* (everything), *stage-viewer* (read-only).
4. **Transport.** HTTPS and WSS with a self-signed certificate (valid 10 years; renewing = pairing again); the app
   pins the SPKI hash. iOS: `NSAllowsLocalNetworking` and own validation in the HTTP and WebSocket handler; Android:
   own validation in `AndroidMessageHandler`. No tunnel, no cloud. The AV network is not reliably shielded, so
   anonymous access is never allowed.
5. **Binding.** The server listens on one configurable network card only (default the LAN/Wi-Fi card, never "all").
   This deviates from BP36 ("loopback only by default"), because the remote has to work over Wi-Fi (V-NET-1).
6. **Revoking.** Revoking a device in the app drops its connection immediately.
7. **Firewall.** A one-off elevated helper (or the administrator) creates the inbound rules for the remote port and
   mDNS, restricted to the chosen network card. The network profile of that card (Private or Public) is checked and
   shown at setup (V-NET-1).

## Protocol (in `Pfc.Contracts`, see spec B09)

- One **WebSocket** per device. On connect a *snapshot* (service, live item, live slide, next slide, Blank/Logo
  state), then **events with a sequence number**. If the app misses a number it requests a new snapshot. No polling.
- Commands: `slide.next`, `slide.prev`, `slide.goto {item, slide}`, `item.goto {item}`, `output.blank {on}`,
  `output.logo {on}`, `output.clear {layer}`. Blank and Logo are therefore not toggles. Every command has a
  `requestId`; PfC answers with `ok` or an error.
- **Idempotent on repeat:** a command sent twice with the same `requestId` counts once (a flaky Wi-Fi network must
  never skip two slides). PfC remembers the last 64 `requestId`s per device, for 60 s.
- **Precondition on the state:** `slide.next` and `slide.prev` carry the sequence number the app based its button on
  (`expectedSeq`); if the state has changed in the meantime, PfC answers `conflict` and does nothing. After
  reconnecting, the app never resends a command that was tapped before the disconnect.
- Version in the handshake (`apiVersion`), so that an older app shows a clear message.
- REST endpoints for pairing and for Bitfocus Companion (a subset with PfC's own endpoints, see B09).

## Norms

| Measure | Norm |
|---|---|
| Tap in the app → command at PfC (Wi-Fi, same LAN) | p95 ≤ 30 ms, measured as half the round trip `requestId` → `ok` in the app |
| Command at PfC → flip on the master output | as L1 (p99 ≤ 40 ms) |
| Event to the app after a change (by anyone) | p95 ≤ 50 ms, with clock synchronisation via a ping in the handshake |
| Reconnect after Wi-Fi loss or return from background (iOS suspends sockets) | automatic, within 2 s; first a new snapshot, never replay an old command |
| Simultaneous remotes | ≥ 5 without measurable effect on L1 and L17 |

The server runs in the app process but on its own thread pool; it must never block the UI thread or the cue path
(L17).

## Build and distribution

- **Codebase:** `src/mobile/Pfc.Remote` (net10.0-android, net10.0-ios), MVVM with CommunityToolkit.Mvvm, shared
  `Pfc.Contracts`. Reuses the project structure and CI of Niels' existing MAUI app; no code from
  other presentation packages.
- **Android:** APK via sideload or the internal test track of Google Play; minimum Android 10. Foreground service of
  type `connectedDevice` (Android 14+) and the `POST_NOTIFICATIONS` permission (Android 13+).
- **iOS/iPadOS:** via TestFlight and later the App Store, on the existing Apple Developer account; the existing iOS
  pipeline of Niels' existing MAUI app (builds and signs without its own Mac) is reused. Minimum iOS 17.
  `NSLocalNetworkUsageDescription` and `NSBonjourServices` (`_pfc._tcp`) in `Info.plist`, otherwise the app does not
  find PfC.
- **App Store and GPL:** the app is GPL-3.0-only (D9) and contains no code from other presentation packages. Distribution via
  the App Store needs care with outside contributions (CLA) and with AI-written code; see V-REM-3.
- **Licence:** `Pfc.Contracts` permissive; the app itself GPL-3.0-only (D9).
- **Testing:** contract tests with golden JSON against the server; a simulator server in the tests so that the app can
  be built and tested without PfC; manual test on one Android phone and one iPhone.
