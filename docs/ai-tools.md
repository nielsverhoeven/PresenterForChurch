# Operating Presenter for Church with Claude and other AI tools

The desktop application can be operated by an AI tool that runs on the same computer, such as the Claude desktop app or Claude
Code. You say what you want ("Make a service for Sunday with these four songs and John 3:16-21"), and the tool does it in the
application. It works with every AI tool that supports local servers of the
[Model Context Protocol](https://modelcontextprotocol.io) (MCP).

Everything is **off until you switch it on**.

## Connect

1. Open *Settings → AI tools* and switch on **Allow AI tools**.
2. Connect your tool:
   - **Claude desktop app:** press *Connect Claude*. The application makes an extension file and opens it in the Claude app;
     choose *Install* there. When nothing opens, open the file yourself in Claude: the page shows where it is.
   - **Claude Code:** copy the command on the page and run it once in a terminal.
   - **Another tool:** copy the configuration on the page into the settings of the tool.
3. Ask the tool something, such as "What is on the screens in Presenter for Church?". The status bar then shows its name.

The connection points to the place where the application is installed. Connect again when you move the application to another folder.

## What a tool can do

| Setting | What it allows |
|---|---|
| *Allow AI tools* | **Look:** songs, Bible passages, themes, services, what is on the screens, a picture of each output. **Prepare:** make a service, open it, add, change, move and remove items; add songs to the library and change them |
| *Allow live control* (a separate switch, off by default) | **Operate the screens:** next, previous, a certain slide, blank, logo, clear, name and role, announcement, message, message to the stage |

Without live control a tool cannot change the screens, and it also leaves the **open service** and its songs alone while something
is on the screens (its name and date too). It can go on preparing other services. With live control on, an AI tool can change the screens in the middle of a
service: switch it on when you want that, and off again afterwards. Both switches work at once, also while a tool is connected.

There is no tool that deletes a song or a service. A change to a song counts for every service that uses it, as in the application
itself. A song or service that a synchronisation changed at the same moment is never overwritten: the change becomes a local copy.

## Privacy and licences

What a tool reads goes to the supplier of that tool. That includes lyrics and Bible texts: check that your licences allow it.
The application itself sends nothing. The settings of phones, passwords and the links with other systems cannot be read by a tool.

## How it works

The AI tool starts `pfc-desktop mcp`. That program has no window; it speaks MCP over standard input and output, and passes each call to
the application that is running, over a named pipe that only your own user account on this computer can open. No network port is
opened, and there is no password to keep. The program may start before the application and stay after it: a call while the application
is closed gets the answer that it must be started.

The names of the changes that tools make are in the log (*Settings → Logs*), without their contents.

| Problem | Remedy |
|---|---|
| The tool says that Presenter for Church does not answer | Start the application, and switch on *Allow AI tools* |
| *Connect Claude* opens nothing | Install the Claude desktop app first, or open the extension file from within Claude (*Settings → Extensions*) |
| "Another copy of the application on this PC already answers AI tools" | Two copies are open. Close one, and switch *Allow AI tools* off and on in the other |
| The tool does not know Presenter for Church, or lost it after an update | Restart the tool |
| Files stay behind after uninstalling | Close the AI tool before you uninstall |
| The tool and the application run as different users, or one of them "as administrator" | Run both in the same way |

## Tools

All names start with `desktop_`. Reading: `get_status`, `search_songs`, `get_song`, `list_bibles`, `read_bible`, `list_themes`,
`list_services`, `get_service`, `get_picture`. Preparing: `create_service`, `update_service`, `open_service`, `add_service_item`,
`update_service_item`, `remove_service_item`, `create_song`, `update_song`. Live: `show_next`, `show_previous`, `show_slide`,
`set_blank`, `set_logo`, `clear_layer`, `show_lower_third`, `show_announcement`, `show_message`, `set_stage_message`.
