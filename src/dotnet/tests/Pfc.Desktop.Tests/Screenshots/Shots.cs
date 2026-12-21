// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Desktop.Views;
using Pfc.Domain;
using Pfc.Show;

namespace Pfc.Desktop.Tests;

/// <summary>
/// Shared by the screenshot tests, which are split per area of the window (one file per work package). They render the main
/// window and the other screens headless. With <c>PFC_UI_SHOTS=&lt;folder&gt;</c> the PNGs are written there (default folder
/// for manual runs: /tmp/pfc-ui-shots); without it the tests only assert that everything rendered.
/// </summary>
public static class Shots
{
    /// <summary>The window sizes every area is looked at: the operator's screen and the preparer's laptop.</summary>
    public static readonly (int Width, int Height) Wide = (1600, 900), Narrow = (1000, 700);

    public static string? ShotsDir()
    {
        string? dir = Environment.GetEnvironmentVariable("PFC_UI_SHOTS");
        if (string.IsNullOrWhiteSpace(dir))
        {
            return null;
        }

        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void Settle()
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    public static WriteableBitmap Shot(Window window, string name)
    {
        Settle();
        WriteableBitmap? frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.True(frame.PixelSize.Width > 100 && frame.PixelSize.Height > 100);
        if (ShotsDir() is { } dir)
        {
            frame.Save(Path.Combine(dir, name + ".png"), new PngBitmapEncoderOptions());
        }

        return frame;
    }

    public static async Task<(TestEnv Env, MainWindow Window, WindowScreenService Screens)> OpenAsync(string language, double width = 1600, double height = 900)
    {
        Loc.SetLanguage(language);
        var window = new MainWindow { Width = width, Height = height };
        WindowScreenService? screens = null;
        TestEnv env = await TestEnv.CreateAsync(language: language, factory: (host, prefs, _, picker) =>
        {
            screens = new WindowScreenService(window);
            return new MainViewModel(host, prefs, new AvaloniaUiDispatcher(), screens, picker);
        });
        window.DataContext = env.Main;
        window.Show();
        Settle();
        return (env, window, screens!);
    }

    public static async Task BuildDemoServiceAsync(TestEnv env)
    {
        await env.Main.Workspace.RenameAsync(Loc.Get("Service.DefaultName"));
        await env.Main.Workspace.AddItemAsync(new TextSlidesItem("Welcome", ["Welcome to the service", "Announcements\nCoffee after the service"]));
        await env.Main.Workspace.AddItemAsync(new SongItem(env.Song1, "Standard"));
        await env.Main.Workspace.AddItemAsync(new BiblePassageItem("TST", BibleReference.Parse("Joh 3:16-19")));
        await env.Main.Workspace.AddItemAsync(new SongItem(env.Song2));
        await env.Main.Workspace.AddItemAsync(new TextSlidesItem("Closing", ["Go in peace"]));
        string song = env.Show.State.Service!.Items[1].ItemId;
        env.Show.Execute(new ItemSelect(song), CommandOrigin.Operator);
        Settle();
        await TestEnv.WaitForAsync(() => env.Main.Grid.Arrangement is not null);
        env.Show.Execute(new SlideGoto(song, 1), CommandOrigin.Operator);
        env.Host.PreviewSource.NewFrame();
        env.Main.Live.Tick();
        Settle();
    }
}
