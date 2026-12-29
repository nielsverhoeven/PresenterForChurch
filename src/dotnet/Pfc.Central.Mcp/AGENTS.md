<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Central.Mcp — MCP server for PfC Central

Purpose: `pfc-central-mcp`, tools for AI assistants on the library API (`docs/mcp-server.md`, `docs/api.md`). Keeps no state.

- `McpProgram`: standard input and output by default, `--http` for streamable HTTP (stateless). `McpSettings`: environment variables, refused with a
  reason when they do not fit together. `CentralApi`: the only place that calls the server.
- **Standard output belongs to the protocol**; logs go to standard error.
- **Over HTTP never use a key of the server for a client that did not prove who it is.** Without OAuth the key of the client is passed on.
- Errors for the assistant are `McpException`s with a sentence that says what to do; other exceptions reach it as "an error occurred".
  They never contain the key. `ArgumentCheck` names a wrong argument.
- Tool names start with `central_` (the desktop application uses `desktop_`), parameters are camel case, and each has a description. Values that
  can be missing are settable properties, not constructor parameters: an answer leaves them out, and strict clients check it against the schema.
- Tools that read are in `*ReadTools`; `PFC_MCP_READ_ONLY` registers only those.
- A change goes through `CentralApi.ChangeAsync`: it keeps fields of a newer server. After a write that succeeded a tool never reports an error.
- `ServiceTurns` lets changes of one service take turns, because assistants call tools side by side.
- Changes of a service are applied to the newest version and repeated when someone else saved in between; a song asks for its revision.

Test: `dotnet test src/dotnet/tests/Pfc.Central.Mcp.Tests` (starts a real server and this program). By hand:
`npx @modelcontextprotocol/inspector --cli <url>/mcp --transport http --header "Authorization: Bearer pfc_..." --method tools/list`.
