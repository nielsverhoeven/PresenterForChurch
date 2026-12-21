// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Headless;
using Pfc.Desktop.Tests;

[assembly: AvaloniaTestApplication(typeof(TestApp))]
// The UI language is process-wide state, so the tests run one at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Pfc.Desktop.Tests;

/// <summary>Headless Avalonia with Skia rendering, so that screenshots show real pixels.</summary>
public static class TestApp
{
    /// <summary>Builds the headless app.</summary>
    public static AppBuilder BuildAvaloniaApp()
    {
        // No web view in tests: the SongSelect screen then shows its "open in your own browser" state.
        Pfc.Desktop.Views.SongSelectView.EmbeddedBrowserEnabled = false;
        return Build();
    }

    private static AppBuilder Build() =>
        AppBuilder.Configure<Pfc.Desktop.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont();
}
