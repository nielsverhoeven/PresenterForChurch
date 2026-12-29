<!-- SPDX-License-Identifier: GPL-3.0-only -->
# The MCP server: PfC Central for AI assistants

With this server an AI assistant (Claude, or any other application that speaks the
[Model Context Protocol](https://modelcontextprotocol.io)) works with the library of [PfC Central](central-server.md):
"Make a draft for next Sunday like last week's, with Psalm 23 after the reading." It is a small separate program that
you run yourself; it keeps no data and talks to the [library API](api.md) of one PfC Central server.

It does not operate the presentation application: it prepares services, it does not change slides on the screen.
The desktop application has [its own tools](ai-tools.md) for that; an assistant can use both side by side.

## What the assistant can do

| Tools | |
|---|---|
| `central_get_status` | Which server, whose key, what it may do |
| `central_search_songs`, `central_get_song`, `central_create_song`, `central_update_song`, `central_delete_song` | Songs |
| `central_list_services`, `central_get_service`, `central_create_service`, `central_update_service`, `central_delete_service` | Services |
| `central_add_service_items`, `central_update_service_item`, `central_move_service_item`, `central_remove_service_item` | The order of a service |
| `central_list_bibles`, `central_read_bible` | Bible passages |
| `central_list_themes`, `central_search_media` | Themes and files to choose in a service |

Uploading files, editing themes, and accounts are done in the web pages. The assistant has the rights of the API key: with
a read-only key it can only look. Everything it changes is in the activity log under the name of the key.
A service made from an earlier one takes over the items, start time and theme, not the people and the notes.

**What the assistant reads goes to the company behind it**, lyrics, Bible texts, and names and notes in services
included. Check whether your licences and your agreements about personal data allow that.

## What you need

PfC Central with the library API (this version or later), and an API key from its page **API keys**. Every
release publishes a ready-made image, `ghcr.io/nielsverhoeven/pfc-central-mcp` (Linux, x64), with the tags `nightly`,
the version and, once there is a stable release, `latest`. To build it yourself, from a clone of this repository:

```
docker build -f src/dotnet/Pfc.Central.Mcp/Dockerfile -t pfc-central-mcp src/dotnet
```

and use `pfc-central-mcp` as the name of the image below (for the compose file: `PFC_MCP_IMAGE=pfc-central-mcp`).

Without Docker, with the .NET 10 SDK: `dotnet publish src/dotnet/Pfc.Central.Mcp -c Release -o pfc-central-mcp`, and use
`dotnet /path/to/pfc-central-mcp/pfc-central-mcp.dll` in place of the `docker run` command below.

## On your own computer

The assistant starts the server itself and talks to it over standard input and output. Nothing listens on the network.

**Claude Code:**

```
claude mcp add pfc-central -e PFC_CENTRAL_URL=https://library.example.org -e PFC_CENTRAL_API_KEY=pfc_... \
  -- docker run -i --rm -e PFC_CENTRAL_URL -e PFC_CENTRAL_API_KEY \
  ghcr.io/nielsverhoeven/pfc-central-mcp:nightly
```

**Claude Desktop** and most others: in the configuration file for MCP servers (`claude_desktop_config.json`):

```json
{
  "mcpServers": {
    "pfc-central": {
      "command": "docker",
      "args": ["run", "-i", "--rm", "-e", "PFC_CENTRAL_URL", "-e", "PFC_CENTRAL_API_KEY",
               "ghcr.io/nielsverhoeven/pfc-central-mcp:nightly"],
      "env": { "PFC_CENTRAL_URL": "https://library.example.org", "PFC_CENTRAL_API_KEY": "pfc_..." }
    }
  }
}
```

The key is then in that file: keep it off shared folders and out of repositories.

## For several people, over HTTP

Run it once on a server, with the option `--http`; the [compose file](../deploy/central/docker-compose.mcp.yml) does that:

```
PFC_CENTRAL_URL=https://library.example.org docker compose -f deploy/central/docker-compose.mcp.yml up -d
```

It listens on `127.0.0.1:8081`. Put a reverse proxy with HTTPS in front of it, for example `https://mcp.example.org`; the
address for clients is then `https://mcp.example.org/mcp` (streamable HTTP; `/healthz` is the health check).

**Every client sends its own API key**, so everybody has their own rights and the server itself holds no key:

```
claude mcp add --transport http pfc-central https://mcp.example.org/mcp --header "Authorization: Bearer pfc_..."
```

### Clients that cannot send a key

Some clients, such as connectors on the web, can only sign in with OAuth. For those the MCP server can stand behind your
own identity provider. It then checks the tokens of that provider and works with **one** API key of its own, so everybody
who may sign in there has the rights of that key. Let the provider decide who that is, and prefer a read-only key or one of an
account made for this.

```
PFC_CENTRAL_API_KEY=pfc_...
PFC_MCP_OAUTH_AUTHORITY=https://auth.example.org/application/o/pfc-mcp/
PFC_MCP_OAUTH_AUDIENCE=<client id>
PFC_MCP_PUBLIC_URL=https://mcp.example.org/mcp
```

Register a client for the assistant at the provider (its redirect address comes from the assistant) and enter the client id
and secret in the assistant. The access token must be a signed JWT whose issuer is the authority, letter for letter, and
whose audience is the one above. The server is then reachable for the assistant's own servers, so on the internet.
This was tested with a test provider; not yet with a real provider or with a web connector.

## Settings

| Variable | Meaning |
|---|---|
| `PFC_CENTRAL_URL` | Address of PfC Central, `https://...` |
| `PFC_CENTRAL_API_KEY` | API key. Not with `--http`, except behind an identity provider |
| `PFC_CENTRAL_ALLOW_HTTP` | `true`: allow `http://` to PfC Central in a private network, such as between two containers. PfC Central itself must then allow it too (`Central__AllowInsecureHttp`), which is not advised; use its https address |
| `PFC_MCP_READ_ONLY` | `true`: offer only the tools that read |
| `PFC_MCP_OAUTH_AUTHORITY`, `PFC_MCP_OAUTH_AUDIENCE`, `PFC_MCP_PUBLIC_URL` | Sign-in with an identity provider, see above |
| `ASPNETCORE_HTTP_PORTS` | Port with `--http` (8080) |

The program refuses to start when the settings do not fit together, and says why.

## When it does not work

Ask the assistant for the status of the library server (`central_get_status`): the answer names the problem. "The API key is
not accepted": make a new one. "May not do that": the key is read only, or your account misses the role. "Not as a PfC
Central library API": the address is wrong, or that server is older than the API.
