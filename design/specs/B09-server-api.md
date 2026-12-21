# B09 — Server API for remote and Companion

| | |
|---|---|
| Phase | 3.6 |
| Requirements | R10 |
| Depends on | B07 (`Pfc.Show`) |
| Design | `04-remote-control.md` |

## Goal
A secure, fast API through which `Pfc.Remote` and Bitfocus Companion run the service, with the same commands as the
operator UI.

## Scope
- In:
  - `Pfc.Server` (Kestrel in the app process, own thread pool); `Pfc.Contracts` (DTOs, envelope, version,
    permissive licence).
  - Network: binds to one configurable NIC (never all interfaces) — a deviation from BP36, see V-NET-1; mDNS
    `_pfc._tcp`, on Windows via `DnsServiceRegister`; firewall rules created by an elevated helper or by the
    admin, limited to the chosen NIC.
  - Pairing: 6-digit code and QR (address, port, certificate fingerprint); the certificate is pinned by SPKI; for
    typed codes the client proves knowledge with an HMAC over the SPKI keyed by the code; rate limit of 5 wrong
    attempts per minute, then a 1-minute block; token per device (only the hash stored); roles remote, operator,
    stage viewer; HTTPS/WSS with a self-signed certificate.
  - Protocol: WebSocket with snapshot + events with sequence number and resync; commands from
    `04-remote-control.md` with `requestId` and idempotency (memory of 64 requestIds per device, 60 s);
    `expectedSeq` mismatch → `conflict`; `output.blank {on}` and `output.logo {on}` are explicit, not toggles.
  - Companion: REST subset (next, previous, item, blank, logo, clear per layer) on own PfC endpoints (no
    third-party compatibility); see V-NDI-5 about self-signed certificates.
  - **Simulator server** (same contract, no engine) for testing B10.
- Out: library management via the API, slide thumbnails (post-MVP), public access or tunnel.

## Acceptance criteria
- [ ] AC1 Request without a valid token → 401; revoked token → connection closed immediately.
- [ ] AC2 Command → `Pfc.Show` p99 ≤ 5 ms on the server; no effect on L1 and L17 with 5 connected remotes.
- [ ] AC3 Duplicate `slide.next` with the same `requestId` → one step (test); the 64-per-device / 60 s memory is tested.
- [ ] AC4 Golden-JSON contract tests for snapshot, all events and all commands, including `conflict` on `expectedSeq`.
- [ ] AC5 A client dropping and returning → resync without missed or duplicate steps (scenario test).
- [ ] AC6 Companion Generic HTTP can drive next/previous/blank with its own token.
- [ ] AC7 The server listens only on the chosen NIC (verified on a machine with two NICs); firewall rules are limited to it.
- [ ] AC9 `slide.next`/`slide.prev` step through every item type (song sections, Bible verse groups, presentation slides, media) and across item boundaries; scenario test over a full service (A6).
- [ ] AC10 Remote button → first frame on the master output measured end to end with `Pfc.Probe` and reported (A7).
- [ ] AC8 Pairing: SPKI pin and HMAC proof verified; the 6th wrong attempt within a minute is rejected and the code blocked for 1 minute.

## Review by Niels
Pair from a phone, revoke a device; get a Companion button working.
