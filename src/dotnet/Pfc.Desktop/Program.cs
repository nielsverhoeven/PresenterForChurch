// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Services;

namespace Pfc.Desktop;

/// <summary>Entry point.</summary>
public static class Program
{
    /// <summary>
    /// Starts the app: <c>pfc-desktop [--library &lt;path&gt;] [--no-engine]</c>. <c>pfc-desktop mcp</c> shows no window: it is the
    /// program an AI tool starts to talk to the application that is running (<see cref="Ai.AiBridge"/>).
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // Before anything else: here standard output belongs to the protocol, and the log to the application itself.
        if (args is [Ai.AiBridge.Argument, ..])
        {
            return Ai.AiBridge.RunAsync().GetAwaiter().GetResult();
        }

        AppLog.Start();
        App.Options = DesktopBootstrap.ParseArguments(args);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Builds the Avalonia app (also used by the headless tests and the designer).</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
