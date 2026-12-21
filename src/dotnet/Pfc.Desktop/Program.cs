// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Services;

namespace Pfc.Desktop;

/// <summary>Entry point.</summary>
public static class Program
{
    /// <summary>Starts the app: <c>pfc-desktop [--library &lt;path&gt;] [--no-engine]</c>.</summary>
    [STAThread]
    public static int Main(string[] args)
    {
        AppLog.Start();
        App.Options = DesktopBootstrap.ParseArguments(args);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Builds the Avalonia app (also used by the headless tests and the designer).</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
