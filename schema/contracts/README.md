<!-- SPDX-License-Identifier: MIT -->
# schema/contracts

`golden/*.json` — one file per message kind of the server ↔ remote protocol (`Pfc.Contracts`, API version 1).
They are the normative examples: `src/dotnet/tests/Pfc.Contracts.Tests` checks that serialising the sample objects
gives exactly these documents and that these documents deserialise back. The server tests and the remote app tests use
the same files. Content is invented placeholder text. See `src/dotnet/Pfc.Contracts/AGENTS.md` for how to change them.

Naming: `client.*` (client → server), `server.*` (server → client), `pair.*` and `error.*` (pairing and errors),
`rest.*` (Companion REST subset).
