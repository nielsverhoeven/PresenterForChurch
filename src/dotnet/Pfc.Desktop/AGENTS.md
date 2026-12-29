<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Desktop — operator desktop app (Avalonia 12.2.2, .NET 10)

Operator UI of Presenter for Church: one main window (menu bar, tool bar, three workspaces, Live column) and one settings
window. Specs: `design/02-operator-ui.md`, `design/07-ui-refresh.md` (layout, colours, menus), `design/specs/B08-operator-ui.md`.

## Boundaries
- Project references: `Pfc.Domain`, `Pfc.Show`, `Pfc.Storage`, `Pfc.Import` (as a library), `Pfc.Bibles`, `Pfc.App`. View models and views reach the
  engine, NDI, remote server and sync server only through the host interfaces in `Hosting/`; `IntegratedAppHost` implements them over `Pfc.App`.
- G-5: the UI thread does no I/O (everything goes through `IUiDispatcher` / background tasks).
- G-6: live actions go only through `ShowController.Execute(..., CommandOrigin.Operator)`; those of AI tools use `CommandOrigin.Api`.
- Strings: the general table `Resources/Strings*.resx` plus one table per area, `Resources/Areas/<Area>*.resx` (Shell, Sources, Slides, Live,
  Settings, Edit, Bible), each in EN (no suffix), `.nl`, `.de`, `.fr`. A key lives in one table; keys of an area table start with `<Area>.`.
  Used in XAML as `{res:T Key}`, in code as `Loc.Get/Format`. `ResourceTests` checks key parity, placeholders and hard-coded XAML text; it does not
  find unused strings. No ResX codegen. Status messages of `Pfc.App` are in `Pfc.App/Resources`, import messages in `Pfc.Import/Resources`.
- Language is chosen in Settings and applied on restart. Key names are written "Ctrl+…" in every language. Placeholder content only; no real lyrics or Bible text.

## File layout
| Folder | Contents |
|---|---|
| `Styles/` | `Tokens.axaml` (colours, measures), `Icons.axaml`, `Controls.axaml` (shared), one file per area; `Styles.axaml` only includes. No literal colours in views or controls |
| `Views/<Area>/` | `Shell`, `Sources`, `Slides`, `Live`, `Settings`, `Edit`, `Bible`. `MainWindow` holds layout, the window key handler and the preview timer |
| `Views/` | `SettingsView`, `OutputsView`, `RemoteView` (settings window and two of its pages), `ScreenWindow` (secondary windows), `SongSelectView` |
| `ViewModels/`, `Controls/` | View models per area; own controls (slide thumbnail, output picture, icon, section brushes) |
| `Services/` | `KeyMap`, `UiPreferences`, `ServiceWorkspace` (the open service), `SectionColors`, `AppLog`, file picker, dispatcher |
| `Hosting/` | Host interfaces and their implementations |
| `Ai/` | The connection with AI tools (MCP), see below |

`MainViewModel` is cut into partial files. An area hooks into construction, rendering and disposal through `On…Created`, `Render…`, `Dispose…`.

| File | Owns |
|---|---|
| `MainViewModel.cs` | Construction, state rendering, workspaces, `Handle`, errors |
| `.Live.cs` | Output buttons, paging, layer rail, quick inputs, pairing banner |
| `.Screens.cs` | Settings window, its notice, SongSelect import |
| `.Menu.cs` | Menu and tool bar state and commands, `CommandFor`, `MenuCommands`, `OutputTools` (one `OutputToolViewModel` per output: its screen, its NDI source, the switches) |
| `.Ai.cs` | `AiTools`: the access for AI tools and its settings page |
| `.Sources.cs`, `.Edit.cs`, `.Bible.cs` | `Sources`; `EditWorkspace`, themes, song editor; `Bible`, `BibleWorkspace`, downloads |

## Commands and shortcuts
- One command object per function. Menu item, tool bar button and shortcut use it: `KeyMap.Map` gives a `KeyCommand`, `CommandFor` gives its command,
  `Handle` runs it. Only the section jump (1–9, R, B) carries its argument in the key. A test checks that menu, tool bar and keys share the objects.
- `MenuCommands` is the one place where the shell names commands of other areas. An item that cannot be used is disabled with a tooltip that says why.
- Alt+↑/↓ and Delete are handled by the service list itself (`SourcesView`), not by `KeyMap`. The shortcut list of Help is in `ShellScreens.cs`.
- A new shortcut goes into `KeyMap`, `CommandFor`, the menu (`InputGesture`), `ShortcutsViewModel` and `docs/getting-started.md`.

## Workspaces
`WorkspaceKind` (Show, Edit, Bible), changed only through `SelectWorkspace`. The Live column stays in all three.

## Settings window
- Pages (`SettingsPage`): General, Slides, Outputs, Phones, Import, Central library, AI tools, CCLI, Logs. `SettingsIndex` (`SettingsViewModel.Pages.cs`)
  holds name, icon, view and searchable strings of each; the search looks through all four languages.
- Settings apply at once (transition and logo reach the engine immediately). Outputs keep **Apply**; a setting that applies at once never carries a
  waiting output edit along (`OutputsViewModel.SettingsWithoutPendingEdits`).
- `MainViewModel.Settings` lives as long as the application, so imports go on when the window is closed; `ShowSettingsNotice` puts the result in a
  strip in the main window. `Settings.OutputsIfMade` reads output state without creating the Outputs page before the host is ready.
- A new page: a `SettingsPage` value, a line in `SettingsIndex.Pages`, a view in `Views/Settings`, a line in `SettingsView.axaml`, strings. `SettingsTests` checks it.

## AI tools (`Ai/`, user guide `docs/ai-tools.md`)
- `pfc-desktop mcp` (`AiBridge`, first thing in `Main`) = MCP over stdin/stdout, passes calls over a per-user named pipe (`AiPipe`) to `AiAccess` in the
  running application. Nothing but the protocol may go to standard output there: no log, no Avalonia.
- `DesktopTools` (+ `.Prepare`, `.Live`): one method per tool, found by its attribute. A new tool: name `desktop_<verb>_<noun>`, title, all hints, a description
  per argument, and errors as `McpException` that say what to do next. `docs/ai-tools.md` lists them; `AiToolsTests` runs them over the whole chain.
- Rules: `ai.enabled` and `ai.live_control` are off by default. A tool that changes the screens goes through `Live(...)`; one that changes the open
  service or its songs through `GuardOpenService()`. No tool deletes songs or services. The log gets tool names, never contents.
- The package stays on 2.4.x while the application is on .NET 10 (`publish-app.sh` refuses the libraries of a later one).

## Live column
- One picture with tabs Audience, Stream, Stage (or all three). Preview frames are copied only for pictures on screen (`AddWatcher` / `IsWatched`).
- `Layers`: one button per `ClearLayer`. `Inputs`: quick inputs (stage message, name and role, notice, message) that replace the old prompt banner.
  `RequestInputFocus` puts the cursor in the open tab's field and brings back a hidden column. Error and pairing banners stay.
- A narrow window shows a strip above the slides instead.

## Sources, slides, Edit, Bible
- **Sources:** services and library; choosing never changes what is live. Removing asks nothing; a bar offers Undo for ten seconds.
  A restored service keeps its id (`ServiceRepository.RestoreAsync`).
- **Pictures from outside:** `SourcesView` and `SlidesView` take dropped files (`Views/DroppedFiles.cs`); both and the picker end in
  `LibraryViewModel.AddPicturesAsync`, which copies each file to `media` next to the library (`Services/MediaLibrary.cs`).
- **Slide grid:** grid, text or list; the View menu runs `SetSlideView`, `LargerSlides`, `SmallerSlides`, `ToggleArrangementBar` of `SlideGridViewModel`.
  Arrangement chips: Ctrl+←/→ choose, Alt+←/→ move, Delete removes. Context menus are `ContextFlyout`s, not `ContextMenu`s, so that the live keys
  can be handed on from them.
- **Edit:** `EditWorkspaceViewModel` owns the one `SongEditorViewModel` and the `ThemesViewModel`. The editor stays when the workspace changes.
  Ctrl+S saves and keeps it open. Opening another song or closing with changes asks in a bar. No key pages inside this workspace; F1–F4 work.
  The lyrics text rules are in `SongLyrics`. "Edit this section" passes the label in `SlideGridViewModel.SectionToEdit`.
- **Theme editor:** `ThemesViewModel` shows the shared `Pfc.Domain.ThemeEditing.ThemeDraft`; new behaviour of the editor belongs there, so that the web
  pages get it too. After a change all bindings are read again (`PropertyChanged("")`). `ThemeCanvas` handles mouse and keys, `BlockGeometry` (`Pfc.Domain`) does the arithmetic,
  `SlidePainter` draws blocks on the canvas and in every `SlideThumbnail`. It approximates the engine; the live picture is the engine's.
  `ThemeCache.DefaultFor(kind)` is the theme of an item without one. `SlideImages` reads pictures in the background, never on the UI thread.
- **Bible:** `BibleViewModel` is the one place to look up and add a passage (at most `MaxVerses` = 200). Downloads are a page inside it
  (`BibleDownloadsViewModel`, `OpenBibleDownloadsCommand`); errors, language names and notes are translated (`Bible.Error.*`, `.Language.*`, `.Note.*`).

## Saving
An item that was loaded into an editor is saved through `Pfc.Sync.LocalEdits` (song editor, arrangement save, theme editor, service edits), so that
a sync cannot be overwritten. Only new items are written directly; `ResourceTests.Only_new_items_are_saved_without_the_guard_of_the_sync` lists them.

## Monitor rule (the same for audience, stream and stage)
The keys below are those of the audience; the stream and the stage have their own (`AppSettings.Stream`, `.Stage`).
- The stored rectangle (position and size) is the choice, and the stored system name (`outputs.audience_monitor_name`, `MonitorInfo.SystemName`)
  must agree with it (`MonitorInfo.Chosen`, `AppSettings.ParseMonitor`, engine `pick_monitor`). The choice also only counts while
  every monitor that was connected when it was made is still there (`outputs.audience_monitor_layout`, `MonitorInfo.LayoutOf`,
  `MonitorLayout.StillThere`); added monitors do not matter. Name and set tell the operator's screen apart from an
  unplugged primary projector whose place it took (on Windows the name is an output slot name, so the set is what holds).
  A choice stored without name or set goes by the rectangle alone and the Outputs page asks to confirm it once
  (`NeedsConfirmation`, `ConfirmMonitorCommand`); nothing is filled in silently. The number counts
  only when no rectangle is stored. An unreadable rectangle means "no monitor chosen". A monitor with a changed resolution must be chosen again.
- Chosen monitor gone: nothing opens elsewhere. An open window whose monitor goes (or that the system moved) is closed,
  reported as failed, and reopens when the monitor is back. The choice and the "on" switch are kept meanwhile (`OutputsViewModel.ChosenMonitorIsAway`):
  Apply still sends the stored monitor, never another one, and the switch can always be switched off (`OutputRouteViewModel.CanSwitchScreen`). The engine reports a changed monitor list by itself, so the page follows.

## Toolkit lessons
- A `Button` raises `Click` before it runs its `Command`: hide its flyout with `Dispatcher.UIThread.Post`.
- A disabled menu item needs `ToolTip.ShowOnDisabled` to show why.
- Keys pressed in a flyout or menu do not reach the window key handler: every area with a popup hands F1–F4 on.
- A `ListBox` eats Enter.
- In tests `RaiseEvent(Button.ClickEvent)` does not run the command: use the automation peer. Wait with `env.WaitForUiAsync`.

## Import from SongSelect
`SongSelectViewModel` + `SongSelectView` (menu item, own `ScreenWindow`): the SongSelect site in the platform web view
(`Avalonia.Controls.WebView`, WebView2 on Windows, profile in `<LocalApplicationData>/PresenterForChurch/songselect-browser`)
next to the songs the user downloaded there. The view injects no script and reads no page; songs come from the watched download
folder, a picked file or the clipboard. Without a web view (Linux, tests, `PFC_NO_EMBEDDED_BROWSER=1`) the screen offers the
user's own browser. Known limit: keys pressed inside the web view do not reach the live shortcuts.
Why it is built this way: `analysis/ccli-integration.md`.

## Integration
Implement `IAppHost` (Show, Library, Preview, Outputs, Remote, Sync) and set `App.HostFactory`
(`AppHostFactory(DesktopOptions, CancellationToken)`). Reuse `DesktopBootstrap.OpenLibraryAsync` and `LibraryUsageSink`.
Stand-alone factory: `DesktopBootstrap.StandaloneFactory` (Null preview/output/remote).

## Run
    dotnet run --project src/dotnet/Pfc.Desktop -- --library /tmp/pfc.db --no-engine
    (or env PFC_LIBRARY=<path>; default <ApplicationData>/PresenterForChurch/library.db)

## Tests and screenshots (headless Skia, no display needed)
    export AVALONIA_TELEMETRY_OPTOUT=1
    dotnet test src/dotnet/tests/Pfc.Desktop.Tests
    PFC_UI_SHOTS=/tmp/pfc-ui-shots dotnet test src/dotnet/tests/Pfc.Desktop.Tests --filter Screenshot
Without `PFC_UI_SHOTS` the screenshot tests only assert that rendering works. Look at the PNGs when changing visuals.

## Output behaviour and diagnostics
- `OutputType` is `WinExe`: no console window on Windows. Everything that would go to the console goes to the log file
  (`Services/AppLog`, `Pfc.App/RollingLog`): `<ApplicationData>/PresenterForChurch/logs/pfc-<time>-<pid>.log`, the last 10
  runs kept, 20 MB per run. Trace output, unhandled exceptions, engine and gateway stderr end up there; Settings shows
  the folder (page Logs) and has an "Open log folder" button.
- **Audience, Stream and Stage each go to a screen, over NDI, or both** (`RoutePreferences` in `UiPreferences`, one
  `OutputRouteViewModel` per output on the Outputs page; setting keys in `Pfc.App.OutputRouteKeys`). A monitor shows one output:
  `UiPreferences.MonitorInUseBy` finds the other one, Apply and the tool bar refuse, and the engine refuses as well.
- **Every screen is off by default** and never opens on a monitor the operator did not choose. The Outputs page
  lists the engine's own monitors (`IOutputHost.GetMonitors`; the main window's screens only before the engine reported),
  *suggests* the first free non-primary one for the audience (`UseSuggestedMonitorCommand`) and stores index **and** rectangle
  (`outputs.<output>_monitor_rect`, physical pixels; see the audience monitor rule above). Without a chosen monitor the
  switch is disabled and Apply refuses to turn it on. When the operator closes the window on the engine side
  (Esc/Alt+F4 on the primary monitor) `IOutputHost.ScreenClosed` switches the preference of that output off.
- `--audience-windowed` (developer switch) forces the audience output on as a normal window on monitor 0; use it under
  Xvfb for screenshots: `xvfb-run -s "-screen 0 1920x1080x24" pfc-desktop --demo --audience-windowed`.
- "Restart engine": Outputs page, Outputs menu and a red item in the status bar (shown while any output is in error).
- The Live column overlays "No signal" and dims the last picture when the preview ring's heartbeat is older than 2 s
  (`IPreviewSource.HeartbeatAge`).
- Live shortcuts also work while a secondary window (settings, SongSelect, shortcuts, ...) has focus: `ScreenWindow` routes
  keys through the same `KeyMap.Map` with the same text-focus rule as the main window.
- CCLI CSV: `;` + UTF-8 BOM when the UI language has a decimal comma (Dutch, German, French) or the OS UI culture does, `,` otherwise;
  the CCLI page says which.
- Avalonia's build-time telemetry is switched off by `src/dotnet/Directory.Build.targets` (the package's `AvaloniaStats`
  target is redefined empty); keep `AVALONIA_TELEMETRY_OPTOUT=1` in scripts as well.
