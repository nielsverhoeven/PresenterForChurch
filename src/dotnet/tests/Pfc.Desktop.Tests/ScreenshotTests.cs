// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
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
/// Renders the main window and the other screens headless. With <c>PFC_UI_SHOTS=&lt;folder&gt;</c> the PNGs are written there
/// (default folder for manual runs: /tmp/pfc-ui-shots); without it the tests only assert that everything rendered.
/// </summary>
public class ScreenshotTests
{
    private static string? ShotsDir()
    {
        string? dir = Environment.GetEnvironmentVariable("PFC_UI_SHOTS");
        if (string.IsNullOrWhiteSpace(dir))
        {
            return null;
        }

        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Settle()
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static WriteableBitmap Shot(Window window, string name)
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

    [AvaloniaFact]
    public void Every_window_shows_the_app_icon()
    {
        var window = new StartupWindow();
        window.Show();
        Settle();
        Assert.NotNull(window.Icon);
        window.Close();
    }

    private static async Task<(TestEnv Env, MainWindow Window, WindowScreenService Screens)> OpenAsync(string language, double width = 1600, double height = 900)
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

    private static async Task BuildDemoServiceAsync(TestEnv env)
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

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("nl")]
    [InlineData("de")]
    [InlineData("fr")]
    public async Task Main_window_renders(string language)
    {
        (TestEnv env, MainWindow window, _) = await OpenAsync(language);
        await using (env)
        {
            await BuildDemoServiceAsync(env);
            WriteableBitmap frame = Shot(window, "main-" + language);
            Assert.Equal(1600, frame.PixelSize.Width);
            Assert.Equal(900, frame.PixelSize.Height);
            Assert.Equal(6, env.Main.Grid.Tiles.Count);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Main_window_in_preview_mode_and_with_a_prompt()
    {
        (TestEnv env, MainWindow window, _) = await OpenAsync("en");
        await using (env)
        {
            await BuildDemoServiceAsync(env);
            env.Prefs.PreviewMode = true;
            string song = env.Show.State.SelectedItemId!;
            env.Show.Execute(new PreviewSelect(song, 3), CommandOrigin.Operator);
            env.Main.Handle(new Pfc.Desktop.Services.KeyAction(Pfc.Desktop.Services.KeyCommand.StageMessageInput));
            env.Main.Prompt!.Text = "Five minutes left";
            Shot(window, "main-preview-prompt-en");
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Main_window_narrow_collapses_the_live_panel()
    {
        (TestEnv env, MainWindow window, _) = await OpenAsync("en", 1000, 760);
        await using (env)
        {
            await BuildDemoServiceAsync(env);
            Assert.True(env.Main.IsNarrow);
            Shot(window, "main-narrow-en");
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Main_window_with_large_slides_and_blank_active()
    {
        (TestEnv env, MainWindow window, _) = await OpenAsync("en");
        await using (env)
        {
            await BuildDemoServiceAsync(env);
            env.Prefs.GridSize = "L";
            env.Show.Execute(new OutputBlank(true), CommandOrigin.Operator);
            Shot(window, "main-large-blank-en");
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("nl")]
    [InlineData("de")]
    [InlineData("fr")]
    public async Task Other_screens_render(string language)
    {
        (TestEnv env, MainWindow window, WindowScreenService screens) = await OpenAsync(language);
        await using (env)
        {
            await BuildDemoServiceAsync(env);

            await env.Main.OpenSongEditorAsync(env.Song1);
            Settle();
            Shot(screens.Last!, "song-editor-" + language);
            screens.Last!.Close();

            await env.Main.OpenThemesCommand.ExecuteAsync(null);
            Settle();
            await TestEnv.WaitForAsync(() => ((ThemesViewModel)screens.Last!.ScreenViewModel).SelectedTheme is not null);
            Settle();
            Shot(screens.Last!, "themes-" + language);
            screens.Last!.Close();

            env.Main.OpenOutputsCommand.Execute(null);
            Settle();
            Shot(screens.Last!, "outputs-" + language);
            screens.Last!.Close();

            env.Host.RemoteHost.Time = TimeProvider.System;
            env.Host.RemoteHost.ConnectedClients = [new Pfc.Desktop.Hosting.ConnectedClient("d1", "Tablet (minister)", RemoteRole.Remote, DateTimeOffset.UtcNow)];
            await env.Main.OpenRemoteCommand.ExecuteAsync(null);
            Settle();
            var remote = (RemoteViewModel)screens.Last!.ScreenViewModel;
            await remote.PairCommand.ExecuteAsync(null);
            Settle();
            Assert.Equal("123 456", remote.CodeDisplay);
            Assert.NotNull(remote.Qr);
            Shot(screens.Last!, "remote-" + language);
            screens.Last!.Close();

            env.Main.OpenSettingsCommand.Execute(null);
            Settle();
            Shot(screens.Last!, "settings-" + language);
            screens.Last!.Close();

            await env.Main.OpenSongSelectCommand.ExecuteAsync(null);
            Settle();
            var songSelect = (SongSelectViewModel)screens.Last!.ScreenViewModel;
            Assert.True(Pfc.Import.SongSelectFile.TryParse(SongSelectViewModelTests.Download, null, out Pfc.Import.SongSelectSong? parsed));
            await songSelect.OfferAsync(parsed!, "placeholder-lyrics.txt");
            Settle();
            Assert.False(songSelect.BrowserAvailable);
            Shot(screens.Last!, "songselect-" + language);
            screens.Last!.Close();

            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Outputs_screen_explains_a_missing_ndi_runtime()
    {
        (TestEnv env, MainWindow window, WindowScreenService screens) = await OpenAsync("en");
        await using (env)
        {
            env.Host.OutputHost.Outputs = [];
            env.Host.OutputHost.Ndi = new Pfc.Desktop.Hosting.NdiSummary(false, 0, 0);
            env.Main.OpenOutputsCommand.Execute(null);
            Settle();
            var vm = (OutputsViewModel)screens.Last!.ScreenViewModel;
            Assert.True(vm.NdiMissing);
            Assert.True(vm.IsEmpty);
            Shot(screens.Last!, "outputs-no-ndi-en");
            screens.Last!.Close();
            window.Close();
        }
    }
}
