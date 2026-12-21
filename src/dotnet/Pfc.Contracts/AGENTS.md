<!-- SPDX-License-Identifier: MIT -->
# Pfc.Contracts — wire contract between server and remote app

Purpose: the DTOs, message envelope, constants and pairing cryptography shared by `Pfc.Server` (ASP.NET Core) and
`Pfc.Remote` (MAUI, Android/iOS). Design: `design/04-remote-control.md`, specs B09 and B10.

Licence: **MIT** (permissive, so that third-party clients such as Companion modules can reuse it). Every file carries
an SPDX header with the identifier MIT. The tests in `tests/Pfc.Contracts.Tests` are GPL-3.0-only.

## Rules
- **No dependency** on UI, engine, storage, ASP.NET or any platform API. BCL only (`net10.0`), so it builds for
  `net10.0-android` and `net10.0-ios` and stays trimming/AOT safe.
- JSON only through the source-generated `PfcJsonContext` (camelCase, enums as strings, nulls omitted, unknown
  properties ignored). No reflection-based serialisation, no `JsonSerializerOptions` of your own on the wire.
- Messages are sealed records in `Messages.cs`, discriminated by `type` (`ClientMessage` / `ServerMessage`).
- Every `event` carries the **full live state**; the service outline travels only in `snapshot` and `service.changed`.
  `seq` is one counter for all three; a gap means "request a snapshot".
- Token on the WebSocket: either `hello.token` or an `Authorization: Bearer` header on the upgrade request; if both are
  present they must be equal. REST always uses the header.
- Pairing: `PairingProof` is the only place that computes or verifies the HMAC proof; server and app both call it.
  Never log codes, tokens or proofs. The same class owns the check code (SAS): phone sends `sasCommitment` = SHA-256(sasNonce) in
  `pair/start`, server answers `serverNonce`, phone reveals `sasNonce` in `pair/complete`; `ComputeSas` (HMAC keyed with the code over
  the label, both nonces, the observed SPKI hash and the sanitised device name) must match byte for byte on both sides (known-vector
  test). These fields are additive and optional on the wire, the server requires them. `DeviceNames.Sanitize` is the one place
  that cleans a device name. REST step/goto/on-off/clear requests take an optional `requestId` for idempotency.
- Sample content (tests, golden files) is invented placeholder text, never real lyrics or Bible text.

## Changing the contract
1. Additive and backwards-compatible (new optional member, new message type that old peers may ignore): keep
   `ApiVersion`. Old peers ignore unknown properties.
2. Breaking (rename, removed member, changed meaning): bump `ContractConstants.ApiVersion`; the server answers an older
   `hello` with `bye {reason: "version"}`.
3. Update the sample in `tests/Pfc.Contracts.Tests/Samples.cs`, regenerate the golden files with
   `PFC_UPDATE_GOLDEN=1 dotnet test tests/Pfc.Contracts.Tests --filter Update_golden`, **review the diff** of
   `schema/contracts/golden/*.json`, and run the full test project. The golden files are the contract; the server and
   the app test against the same files.
4. Update `design/04-remote-control.md` / B09 if behaviour (not only shape) changes.
