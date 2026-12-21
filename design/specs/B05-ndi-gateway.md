# B05 — NDI gateway and NDI outputs

| | |
|---|---|
| Phase | 2.1 (spike S1), then 3.2 |
| Requirements | R0, R3, R6, R7 |
| Depends on | B01, B03; for 3.2 also B04; V-PC-1 (production PC) |
| Design | `03-outputs-and-ndi.md`; target architecture §2.5, §5.2 |

## Goal
PfC publishes the output profiles Audience, Stream (with alpha) and Stage as NDI sources on a chosen network card, with the
latency and stability of L3, L4, L10 and L11.

## Scope
- In: `Pfc.Interop.Ndi` (`LibraryImport`, runtime loaded dynamically); `Pfc.NdiGateway` (NativeAOT, one process per
  NIC, one send thread per source); shm contract `schema/shm/v1.md` (ring of 3 slots, header with receiver count;
  the alpha convention — premultiplied or straight, and range — is fixed there per the NDI SDK docs); the gateway
  self-paces on the rational frame rate and continues timecode when no slot arrives within 1.5 periods; engine:
  RGBA → UYVY/UYVA in a compute shader and asynchronous readback; launcher sets `NDI_CONFIG_DIR` per gateway
  (adapters, discovery server); fill+key as an option; repeat the last frame on stall and during restart; settings
  and status for the Outputs screen; detection of a missing NDI runtime.
- Discovery: verify whether any mDNS fallback exists when a discovery server is configured.
- Out: NDI receive in the operator UI (post-MVP), NDI audio (after B06), OMT, DeckLink.
- Rule: measurements on the production PC are made only outside service times, announced to Niels in advance.

## Interfaces
- `schema/shm/v1.md` (engine ↔ gateway), `engine/v1` messages `OutputConfig`, `OutputStatus`.
- Gateway configuration as JSON from the launcher; status back over a named pipe.

## Acceptance criteria
- [ ] AC1 Three sources at once (1080p30 UYVY, 1080p60 UYVA, 1080p30 UYVY) visible in NDI Studio Monitor and on an
      NDI→HDMI decoder via the discovery server.
- [ ] AC2 L3 p99 ≤ 35 ms and L4 p99 ≤ 4 frames, measured with `Pfc.Probe` on the production PC.
- [ ] AC3 L11: 0 unintended drops in a 4-hour soak with changing slides.
- [ ] AC4 Two gateways on two NICs: each source visible only on the network of its NIC.
- [ ] AC5 A source without a receiver costs no encode time (CPU measurement with and without receiver).
- [ ] AC6 Gateway `kill` → source back under the same name ≤ 1 s; engine `kill` → receiver sees the last frame, not black, and no timecode jump.
- [ ] AC7 Alpha is correct: lower third over a test image in the streaming software with no fringes (golden frame); depends on V-NDI-2 and V-NDI-4.
- [ ] AC9 A test frame with semi-transparent edges (alpha 0–255 gradient) arrives correctly in the stream PC's receiver; the premultiplied/straight convention is documented in `schema/shm/v1.md` (A3).
- [ ] AC8 Text-raster choice (BP24: Parley vs skia-safe) presented with a measurement report.

## Review by Niels
Read the latency figures; view the Stream source with alpha in your own streaming software over a camera image;
pull a cable out of a NIC and plug it back in.
