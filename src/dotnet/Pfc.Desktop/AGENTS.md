<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Desktop — operator desktop app (Avalonia 12.2.2, .NET 10)

Operator UI of Presenter for Church: service list, library, slide grid, live panel, song editor,
themes, outputs, remote devices, settings. Specs: `design/02-operator-ui.md`, `design/specs/B08-operator-ui.md`.

## Boundaries
- References only `Pfc.Domain`, `Pfc.Show`, `Pfc.Storage`, `Pfc.Import` (as a library). It knows nothing about
  the engine, NDI or the server: those arrive through the host interfaces in `Hosting/`.
- G-5: the UI thread does no I/O (everything goes through `IUiDispatcher` / background tasks).
- G-6: live actions go only through `ShowController.Execute(..., CommandOrigin.Operator)`.
- Strings: `Resources/Strings.resx` (EN) and `Strings.nl.resx` (NL), used in XAML as `{res:T Key}` and in code as
  `Loc.Get/Format`. `ResourceTests` checks key parity, placeholders and hard-coded XAML text. No ResX codegen.
- Language is chosen in Settings and applied on restart. Placeholder content only; no real lyrics or Bible text.

## Integration
Implement `IAppHost` (Show, Library, Preview, Outputs, Remote) and set `App.HostFactory`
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
