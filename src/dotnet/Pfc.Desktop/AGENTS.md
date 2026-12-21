<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Desktop — operator desktop app (Avalonia 12.2.2, .NET 10)

Operator UI of Presenter for Church: service list, library, slide grid, live panel, song editor,
themes, outputs, remote devices, settings. Specs: `design/02-operator-ui.md`, `design/specs/B08-operator-ui.md`.

## Boundaries
- References only `Pfc.Domain`, `Pfc.Show`, `Pfc.Storage`, `Pfc.Import` (as a library). It knows nothing about
  the engine, NDI or the server: those arrive through the host interfaces in `Hosting/`.
- G-5: the UI thread does no I/O (everything goes through `IUiDispatcher` / background tasks).
- G-6: live actions go only through `ShowController.Execute(..., CommandOrigin.Operator)`.
- Strings: `Resources/Strings.resx` (EN) and `Strings.nl/.de/.fr.resx`, all embedded in the assembly, used in XAML as `{res:T Key}` and in code as
  `Loc.Get/Format`. The languages are listed in `Pfc.Domain/UiLanguages.cs`; a new string needs all four files.
  Status messages that `Pfc.App` produces are in `Pfc.App/Resources/Messages*.resx`. `ResourceTests` checks key parity, placeholders and hard-coded XAML text. No ResX codegen.
- Language is chosen in Settings and applied on restart. Placeholder content only; no real lyrics or Bible text.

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
  the folder and has an "Open log folder" button.
- The **audience screen is off by default** and never opens on a monitor the operator did not choose. The Outputs screen
  lists the engine's own monitors (`IOutputHost.GetMonitors`; the main window's screens only before the engine reported),
  *suggests* the first non-primary one (`UseSuggestedMonitorCommand`) and stores index **and** rectangle
  (`outputs.audience_monitor_rect`, physical pixels); the engine matches the rectangle first. Without a chosen monitor the
  switch is disabled and Apply refuses to turn it on. When the operator closes the window on the engine side
  (Esc/Alt+F4 on the primary monitor) `IOutputHost.AudienceScreenClosed` switches the preference off.
- `--audience-windowed` (developer switch) forces the audience output on as a normal window on monitor 0; use it under
  Xvfb for screenshots: `xvfb-run -s "-screen 0 1920x1080x24" pfc-desktop --demo --audience-windowed`.
- "Restart engine": Outputs screen and a red item in the status bar (shown while any output is in error).
- The Live panel overlays "No signal" and dims the last picture when the preview ring's heartbeat is older than 2 s
  (`IPreviewSource.HeartbeatAge`).
- Live shortcuts also work while a secondary window (song editor, themes, outputs, ...) has focus: `ScreenWindow` routes
  keys through the same `KeyMap.Map` with the same text-focus rule as the main window.
- CCLI CSV: `;` + UTF-8 BOM when the UI language has a decimal comma (Dutch, German, French) or the OS UI culture does, `,` otherwise;
  the Settings screen says which.
- Avalonia's build-time telemetry is switched off by `src/dotnet/Directory.Build.targets` (the package's `AvaloniaStats`
  target is redefined empty); keep `AVALONIA_TELEMETRY_OPTOUT=1` in scripts as well.
