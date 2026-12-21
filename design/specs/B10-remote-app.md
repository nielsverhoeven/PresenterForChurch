# B10 — Pfc.Remote (MAUI, iOS and Android)

| | |
|---|---|
| Phase | 3.6 (new in the MVP, D3) |
| Requirements | R10 |
| Depends on | B09 (contract and simulator server); can start as soon as the contract exists |
| Design | `04-remote-control.md` |

## Goal
An app on iPhone, iPad and Android with which the remote operator safely and without delay moves to the next and
previous slide, sees the service and can pick an item (D7).

## Scope
- In:
  - Screens: Pairing, Control, Service (phone portrait; tablet landscape side by side).
  - Connection: discovery via NWBrowser (iOS) and NsdManager (Android); manual address fallback, also when the iOS
    local-network permission is denied; QR scan and code; certificate pinning; token in the OS secure storage;
    automatic reconnect with resync.
  - iOS: `NSAllowsLocalNetworking`, `NSLocalNetworkUsageDescription`, `NSBonjourServices` `_pfc._tcp`; custom
    validation in the HTTP/WebSocket handler.
  - Android: custom validation in `AndroidMessageHandler`; foreground service of type `connectedDevice`
    (Android 14+) with notification buttons; `POST_NOTIFICATIONS` (Android 13+).
  - Input and comfort: volume keys (Android, configurable; only while the app is in the foreground in the MVP);
    Bluetooth clicker and keyboard (both); screen on; haptics; EN, NL, DE and FR.
  - CI builds: Android APK and iOS via the existing TestFlight pipeline (`Pfc.Mobile.sln`, see B01).
- Out (all post-MVP): thumbnails, stage message, timers, lower thirds, Live Activity (needs a native Swift
  ActivityKit extension).

## Acceptance criteria
- [ ] AC1 Spike: WSS with SPKI pinning works on a real iPhone and a real Android phone.
- [ ] AC2 Tap → command at PfC p95 ≤ 30 ms on the church wifi, measured in the app as half the round trip
      `requestId` → `ok`.
- [ ] AC3 Wifi off/on and app to background and back: reconnected within 2 s with the correct state; an old command
      is never replayed.
- [ ] AC4 Works against the simulator server without PfC (UI tests in CI).
- [ ] AC5 Contract tests green against the same golden JSON as B09.
- [ ] AC6 Volume keys (Android, foreground) and a Bluetooth clicker (both) control next/previous.
- [ ] AC7 With iOS local-network permission denied, the manual address fallback still connects.
- [ ] AC8 No code from other presentation packages or their mobile apps.

## Review by Niels
Follow a rehearsal service from an iPhone and an Android phone at the same time; switch wifi off briefly.
