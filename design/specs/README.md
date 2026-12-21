# Build specs

One spec per building block. An agent builds against exactly one spec; Niels reviews against the acceptance criteria.
New specs follow [`_template.md`](_template.md). Order and phase follow `plan/plan-v0.3.md`, with the changes
from `../README.md`.

| Spec | Building block | Phase (plan v0.3) | Requirements | Status |
|---|---|---|---|---|
| [B01](B01-foundation.md) | Code layout, CI, licence setup | 0.1 | — | draft |
| [B02](B02-legacy-import.md) | Legacy import → PfC library | 0.2 | R13, R2 | draft |
| [B03](B03-probe.md) | `Pfc.Probe` v0, measurement harness | 0.3 | R0 | draft |
| [B04](B04-engine-core.md) | Engine core: process, schema, layers, text, screens (S3) | 2.2, 3.1 | R0, R1, R5 | draft |
| [B05](B05-ndi-gateway.md) | NDI gateway and NDI outputs (S1) | 2.1, 3.2 | R0, R3, R6, R7 | draft |
| [B06](B06-media.md) | Media: video, stills, audio, hardware decode (S2) | 2.3, 3.3 | R11, R12 | draft |
| [B07](B07-domain-storage.md) | Domain and storage: songs, services, Bibles, themes, CCLI | 3.4 | R2, R8, R13 | draft |
| [B08](B08-operator-ui.md) | Operator UI (Avalonia): main screen and shortcuts | 3.5 | R1, R13 | draft |
| [B09](B09-server-api.md) | Server API: pairing, WebSocket, Companion subset | 3.6 | R10 | draft |
| [B10](B10-remote-app.md) | `Pfc.Remote`: MAUI app for iOS and Android | 3.6 (new) | R10 | draft |
| [B11](B11-installer.md) | Installer, signing, updates | 3.7 | — | draft |

B09 and B10 can start in parallel with B08 as soon as `Pfc.Show` (from B04/B07) accepts commands; until then B10
builds against the simulator server from B09.
