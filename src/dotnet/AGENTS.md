<!-- SPDX-License-Identifier: GPL-3.0-only -->
# src/dotnet — .NET solution `Pfc.sln`

Purpose: application, UI, server, engine client and the NDI gateway (design `05-system.md`).

| Project | Purpose | Licence |
|---|---|---|
| `Pfc.Interop.Shm` | Reader of the ring `schema/shm/v1.md` (claim protocol, header validation) | GPL-3.0-only |
| `Pfc.Interop.Ndi` | NDI binding: runtime loaded dynamically, function pointers, `ndi-config.v1.json` per gateway | GPL-3.0-only WITH NDI exception |
| `Pfc.NdiGateway` | NativeAOT exe: one process per NIC, one send loop per source, repeat on stall | GPL-3.0-only WITH NDI exception |
| `tests/Pfc.NdiGateway.Tests` | Unit and contract tests, fakes for NDI and the clock | GPL-3.0-only |
| `Pfc.Domain`, `Pfc.Storage`, `Pfc.Import` | Domain model, SQLite library (songs, Bibles, themes, services, settings, usage), legacy import (`pfc-import`) | GPL-3.0-only |
| `Pfc.Bibles.Catalog` | Catalogue of freely usable Bible translations, checked download, OSIS/USFX readers, Zefania writer; shared by `Pfc.Bibles`, the desktop application and `Pfc.Central` (depends on `Pfc.Domain` only) | GPL-3.0-only |
| `Pfc.Bibles` | Installs translations of the catalogue in the library of the application (`pfc-bibles`) | GPL-3.0-only |
| `Pfc.Show` | `ShowController`: the single source of truth for what is live (G-6) | GPL-3.0-only |
| `Pfc.Contracts`, `Pfc.Server`, `Pfc.Server.Simulator` | Remote API contract (MIT), HTTPS/WSS server, simulator without engine | MIT / GPL-3.0-only |
| `Pfc.Engine.Client` | Drives `pfc-engine`, supervises it, hosts the NDI gateways, reads the preview rings | GPL-3.0-only |
| `Pfc.App` | **Composition root** (`PfcApplication`): library, show, themes in memory, engine + gateways + previews, remote server, status | GPL-3.0-only |
| `Pfc.Desktop` | Operator UI (Avalonia); `IntegratedAppHost` is the real host over `Pfc.App` (`--no-engine` = stand-alone) | GPL-3.0-only |
| `Pfc.Host` | `pfc-host`: the same application without a window (servers, tests, trying the remote app) | GPL-3.0-only |
| `tests/Pfc.App.Tests` | End-to-end tests with the real engine: pair, WSS, previews, engine crash, degradation | GPL-3.0-only |
| `Pfc.Import.Songs` | Reads SongSelect downloads and pasted lyrics into songs, and the rule for a song that exists already; shared by `Pfc.Import`, the desktop application and `Pfc.Central` (depends on `Pfc.Domain` only) | GPL-3.0-only |
| `Pfc.Central.Contracts` | Wire contract of sync protocol v1 (payloads reuse `Pfc.Domain` records) | GPL-3.0-only |
| `Pfc.Central` | **PfC Central**: the central library server (`pfc-central`): Blazor pages, sync API, accounts and roles, SQLite or PostgreSQL; `Dockerfile` (design `08-central-server.md`) | GPL-3.0-only |
| `Pfc.Central.Mcp` | MCP server (`pfc-central-mcp`) on the library API of `Pfc.Central`, over standard input and output or HTTP; `Dockerfile` (`docs/mcp-server.md`) | GPL-3.0-only |
| `Pfc.Sync`, `Pfc.Sync.Cli` | The application side of sync: `CentralClient`, `SyncEngine`; `pfc-sync` connects and synchronises a library without the desktop app | GPL-3.0-only |
| `tests/Pfc.Central.Tests`, `tests/Pfc.Central.Mcp.Tests`, `tests/Pfc.Sync.Tests` | Server tests (API, pages, sign-in with an in-test identity provider, end-to-end sync); engine tests against a fake server | GPL-3.0-only |

Rules
- The NDI runtime is loaded only by `Pfc.NdiGateway` (and later `Pfc.Probe`), never shipped (G-4, B05).
- Everything on the send path must stay NativeAOT-compatible: no reflection, JSON only via
  `Utf8JsonWriter` or source generators. `dotnet publish Pfc.NdiGateway -r <rid>` must give 0 warnings.
- `clock_video = false`: the engine paces; the gateway only repeats on stall, half a period behind the grid.
- Struct layouts in `NdiNative.cs` are checked by `ContractTests`; change both together.
- No church-specific names or addresses: examples use `192.0.2.x` and `discovery.example`.

- `Pfc.App` degrades per part (engine missing, NDI runtime missing, port in use, no network) and reports it in `PfcApplication.Status`; never let one part's failure stop another.
- The remote server binds one address (first operational LAN IPv4 by default, never all interfaces); every new device must be confirmed by the operator (`PairingApprover`, comparing the check code) unless a test/simulator host sets `AllowUnapprovedPairing` explicitly.

- `Pfc.Server` is the remote-control server inside the desktop app; `Pfc.Central` is the separate central library server. They share nothing but `Pfc.Domain`.
- Sync never runs on the cue path and never touches the live show (G-5, G-6); the server is never needed to run a service.

Test: `dotnet test Pfc.sln`. `PFC_CENTRAL_TEST_POSTGRES=<connection string>` also runs the server tests on PostgreSQL. Set `PFC_ENGINE_BIN` to a built `pfc-engine` to run the cross-language test.
