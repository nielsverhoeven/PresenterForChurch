<!-- SPDX-License-Identifier: GPL-3.0-only -->
# The library API of PfC Central

Other programs can work with the shared library of [PfC Central](central-server.md): songs, services, themes, Bibles
and media. For AI assistants there is a ready-made [MCP server](mcp-server.md) on top of this API.

## A key

Every call needs a personal **API key**. In the web pages: **API keys → Make a key**. Choose a name, *read only* or *read
and write*, and how long it is valid. The key (`pfc_...`) is shown once; the server only keeps a hash of it.

- A key works in the name of the person who made it and never allows more than their roles do: a library editor changes
  songs, themes, Bibles and media, a service planner changes services. When an administrator changes the
  roles, the key follows at once.
- A key stops when it ends, is revoked, or its account is disabled or deleted. Administrators see and revoke
  everybody's keys.
- **A key does not end when its owner changes their password or loses access at the identity provider.** Roles that come
  from the provider are read when the person signs in, not by a key. When someone leaves: disable the account under
  **Users**, which stops its keys at once.
- Accounts, devices, keys and the activity log cannot be reached with a key.
- Activity shows changes as `someone@example.org (API: name of the key)`.

```
curl -H "Authorization: Bearer $PFC_KEY" "https://library.example.org/api/v1/songs?search=psalm%2023"
```

The API only answers over HTTPS (or on the machine itself), and takes 600 calls a minute from one address.

## Calls

All under `https://<your server>/api/v1`. The full description of every field is in OpenAPI form at
`/api/v1/openapi.json`; it needs no key, and tools can make a client from it.

| Call | What it does |
|---|---|
| `GET /me` | The server, whose key this is and what it may do |
| `GET /songs`, `/themes`, `/services`, `/bibles`, `/media` | A list, in pages: `?search=`, `?page=` (from 1), `?pageSize=` (50, at most 200) |
| `GET /services?from=2027-01-01&to=2027-01-31&status=ready` | Services of a period, in order of date |
| `GET /<kind>/{id}` | One item with its content |
| `POST /songs`, `/themes`, `/services` | Adds an item; the body is its content. Answers 201 with the item |
| `PUT /<kind>/{id}` | Replaces the content (of a Bible or media file: its name and other details) |
| `DELETE /<kind>/{id}` | Deletes the item, also from the applications at their next sync |
| `GET /services/{id}/check` | `issues`: what is missing before the service is ready; `titles`: the title of every entry by its id |
| `POST /services/{id}/duplicate` | A copy as a draft, with the people and notes too. Optional body: `date`, `name`, `startTime`, `notes` and `people` that differ; `"notes": ""` and `"people": []` leave them out |
| `GET /bibles/{id or translation id}/passage?reference=John 3:16-21` | The verses of a passage |
| `POST /media?fileName=picture.png&tags=a,b` | Uploads a file; the body is the file itself |
| `POST /bibles?translationId=KJV&name=...&language=en` | Uploads a Bible; the body is a Zefania XML file |
| `GET /media/{id}/file`, `/bibles/{id}/file` | The file |

A song and a service look like this:

```json
{ "title": "A song", "authors": ["Someone"], "songbook": "Songbook", "songbookNumber": 12,
  "sections": [ { "kind": "verse", "number": 1, "lines": ["First line", "Second line"] },
                { "kind": "chorus", "number": 1, "lines": ["The chorus"] } ],
  "arrangements": [ { "name": "Short", "sectionLabels": ["V1", "R"] } ] }
```

```json
{ "name": "Morning service", "date": "2027-01-10", "startTime": "10:00:00", "status": "draft",
  "entries": [ { "kind": "song", "songId": "5f0c...", "arrangement": "Short" },
               { "kind": "bible", "translationId": "KJV", "reference": "John 3:16-21" },
               { "kind": "text", "title": "Welcome", "slides": ["Good morning"] } ] }
```

Leave the `id` of a new entry out; keep the ids of entries that were there. A service with status `ready` goes to the
applications at their next sync.

## Changing without overwriting someone's work

Every item has a `revision`, which is also the `ETag` of the answer. To change or delete an item, send the revision you
read:

```
curl -X PUT -H "Authorization: Bearer $PFC_KEY" -H 'If-Match: "1042"' -d @song.json \
  https://library.example.org/api/v1/songs/5f0c...
```

When someone changed the item in the meantime the answer is 412: read it again and repeat your change on the new
version. `If-Match: *` overwrites whatever is there. A `PUT` replaces the whole content, so send the fields you did not
change too.

## Errors

`{"code": "...", "message": "..."}`, with a message for people.

| Status | Code | Meaning |
|---|---|---|
| 400 | `bad_request`, `invalid_payload`, `https_required` | The message says what does not fit |
| 401 | `unauthorized` | No key, or a key that has ended or was revoked |
| 403 | `forbidden` | A read-only key, or the role is missing |
| 404 | `not_found` | No such item or call |
| 409 | `in_use` | Another item uses this one; `?force=true` deletes it all the same |
| 412 | `conflict` | Changed since you read it |
| 413 | `too_large` | Larger than the server accepts |
| 428 | `revision_required` | `If-Match` is missing |
| 429 | `rate_limited` | Wait a minute |

New fields can appear within v1. Ignore the ones you do not know, but **send them back in a `PUT`**: what is left out is emptied. A
name the server does not know is refused with 400, so a typing error never empties a field. Song texts and most Bibles are under licence: what a
program does with them is the responsibility of the church, as in the web pages.
