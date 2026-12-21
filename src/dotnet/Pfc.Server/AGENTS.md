<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Server — remote-control server (B09)

Purpose: HTTPS + WSS server hosted in-process by the desktop app. Pairing, token auth with roles, WebSocket snapshot + events,
commands through `ShowController`, REST subset for Companion, mDNS advertising. Spec: `design/specs/B09-server-api.md`,
`design/04-remote-control.md`. Wire contract: `Pfc.Contracts` (golden JSON in `schema/contracts/golden`).

## Public API (a host composes this)
- `new RemoteServer(RemoteServerOptions, ShowController, IRemoteDeviceStore)` → `StartAsync` / `StopAsync` / `DisposeAsync`.
- `Endpoint` (real bound address and port), `SpkiHash`, `BeginPairing(role) → PairingOffer {Code, ExpiresAt, Role, QrPayload}`,
  `CancelPairing`, `IsPairingOpen`, `ConnectedClients`, `ListDevicesAsync`, `RevokeDeviceAsync`.
- Events: `DevicePaired`, `ClientConnected`, `ClientDisconnected`, `ConnectedClientsChanged`, `CommandHandled` (any thread; keep handlers fast).
- `IRemoteDeviceStore`: `StorageRemoteDeviceStore` (over `Pfc.Storage`) and `InMemoryRemoteDeviceStore` (tests, simulator).
- `IServiceAdvertiser`: `NullServiceAdvertiser` (default) and `MdnsServiceAdvertiser` (Makaretu.Dns.Multicast.New, MIT).
- The host should set `RemoteServerOptions.PairingApprover` so the operator confirms every new device (see `PairingManager` remarks).

## Decisions and invariants
- **Wire `seq` is `ShowState.Seq`.** One counter, owned by `Pfc.Show`; `expectedSeq` is compared by the controller. Never add a second counter.
- One state change → one message: `event`; `service.changed` when only the outline changed; `snapshot` when both changed.
  A connection that missed frames (bounded queue of 16, oldest dropped) gets a `snapshot` instead (`FrameCursor`).
- **G-6:** every command goes through `ShowController.Execute` (`CommandDispatcher`); remote origin `CommandOrigin.Remote(deviceId)`, REST `Api(deviceId)`.
- **G-5:** `StateChanged` handler only enqueues; one broadcaster task maps and serialises once per state; one send loop per socket;
  slow sockets are bounded and dropped, never awaited by the show.
- Idempotency: last 64 request ids per device for 60 s, replayed from memory, survives reconnects (`CommandDispatcher`). REST has none.
- Roles: `remote` navigates + blank/logo/clear; `operator` the same plus everything added later; `stage-viewer` read-only (`forbidden`).
- `output.clear` layer `overlay` maps to Logo off; `lowerThird`, `message`, `slide`, `all` map one to one.
- Binding: one address, loopback by default; all interfaces only with `AllowAllInterfaces`. No HTTP listener.
- Certificate: self-signed ECDSA P-256, 10 years, PFX in `DataDirectory` with user-only permissions; clients pin the SPKI hash.
- Never log codes, tokens or proofs. Tokens are stored as SHA-256 only (`RemoteDeviceRepository.HashToken`).
- `FixedPairingCode` is for the simulator only.

## Known limits
- A proof from `pair/start` lets an attacker on the LAN guess the 6-digit code offline during the 2-minute window; mitigated by
  the proof cap per code, rate limits, single use and the operator approval hook, not eliminated. The QR path is not affected.
- Revoking only works through `RemoteServer.RevokeDeviceAsync` (it closes the sockets); revoking in the database alone is seen at next connect.
- `LiveState.Slides` lists the live item only; when nothing is live it is empty.

Test: `dotnet test tests/Pfc.Server.Tests`. Simulator: `dotnet run --project Pfc.Server.Simulator -- --bind <ip> --pair-code 123456 --print-qr`.
