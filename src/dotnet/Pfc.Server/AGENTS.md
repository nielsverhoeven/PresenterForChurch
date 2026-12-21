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
- Pairing needs an approver: set `RemoteServerOptions.PairingApprover` (throw `TimeoutException` when nobody answered → 408 `approval_timeout`), or explicitly `AllowUnapprovedPairing = true` (simulator/tests/`Pfc.Host --approve-all`). Without either, pairing is refused. The approver gets the check code (SAS), remote address and request count.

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
- A proof from `pair/start` lets an attacker on the LAN guess the 6-digit code offline during the 2-minute window (also on the QR
  path: the QR carries the code and the key, but a relay of the phone still needs the code to be right). Mitigated by the check code
  (SAS, commit-reveal: phone commits `SHA-256(sasNonce)` in `pair/start`, reveals it in `pair/complete`) that the operator compares,
  per-address limits, the proof cap per code and single use; not eliminated (V-REM-5, PAKE).
- Sockets: only pre-`hello` sockets count against `MaxAnonymousSockets`(32)/`PerAddress`(4); `HelloTimeout` 3 s; a Bearer token at the
  upgrade skips the anonymous limits; `MaxConnectionsPerAddress` 64 at TCP level (`ConnectionLimiter`).
- Revoking only works through `RemoteServer.RevokeDeviceAsync` (it closes the sockets); revoking in the database alone is seen at next connect.
- `LiveState.Slides` lists the live item only; when nothing is live it is empty.

Test: `dotnet test tests/Pfc.Server.Tests`. Simulator: `dotnet run --project Pfc.Server.Simulator -- --bind <ip> --pair-code 123456 --print-qr`.
