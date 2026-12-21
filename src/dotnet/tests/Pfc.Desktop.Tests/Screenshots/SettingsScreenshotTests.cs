// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Headless.XUnit;
using Pfc.Desktop.ViewModels;
using Pfc.Desktop.Views;
using Pfc.Domain;

namespace Pfc.Desktop.Tests;

/// <summary>Settings, outputs and phones.</summary>
public class SettingsScreenshotTests
{
    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("nl")]
    [InlineData("de")]
    [InlineData("fr")]
    public async Task Outputs_phones_and_settings_render(string language)
    {
        (TestEnv env, MainWindow window, WindowScreenService screens) = await Shots.OpenAsync(language);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);

            await env.Main.OpenSettings(SettingsPage.Outputs);
            Shots.Settle();
            Shots.Shot(screens.Last!, "outputs-" + language);
            screens.Last!.Close();

            env.Host.RemoteHost.Time = TimeProvider.System;
            env.Host.RemoteHost.ConnectedClients = [new Pfc.Desktop.Hosting.ConnectedClient("d1", "Tablet (minister)", RemoteRole.Remote, DateTimeOffset.UtcNow)];
            await env.Main.OpenSettings(SettingsPage.Phones);
            Shots.Settle();
            var remote = (RemoteViewModel)screens.Last!.ScreenViewModel;
            await remote.PairCommand.ExecuteAsync(null);
            Shots.Settle();
            Assert.Equal("123 456", remote.CodeDisplay);
            Assert.NotNull(remote.Qr);
            Shots.Shot(screens.Last!, "remote-" + language);
            screens.Last!.Close();

            await env.Main.OpenSettings(SettingsPage.General);
            Shots.Settle();
            Shots.Shot(screens.Last!, "settings-" + language);
            screens.Last!.Close();

            await env.Main.OpenSongSelectCommand.ExecuteAsync(null);
            Shots.Settle();
            var songSelect = (SongSelectViewModel)screens.Last!.ScreenViewModel;
            Assert.True(Pfc.Import.SongSelectFile.TryParse(SongSelectViewModelTests.Download, null, out Pfc.Import.SongSelectSong? parsed));
            await songSelect.OfferAsync(parsed!, "placeholder-lyrics.txt");
            Shots.Settle();
            Assert.False(songSelect.BrowserAvailable);
            Shots.Shot(screens.Last!, "songselect-" + language);
            screens.Last!.Close();

            window.Close();
        }
    }

    [AvaloniaFact]
    public void Every_window_shows_the_app_icon()
    {
        var window = new StartupWindow();
        window.Show();
        Shots.Settle();
        Assert.NotNull(window.Icon);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Outputs_screen_explains_a_missing_ndi_runtime()
    {
        (TestEnv env, MainWindow window, WindowScreenService screens) = await Shots.OpenAsync("en");
        await using (env)
        {
            env.Host.OutputHost.Outputs = [];
            env.Host.OutputHost.Ndi = new Pfc.Desktop.Hosting.NdiSummary(false, 0, 0);
            env.Main.OpenOutputsCommand.Execute(null);
            Shots.Settle();
            var vm = (OutputsViewModel)screens.Last!.ScreenViewModel;
            Assert.True(vm.NdiMissing);
            Assert.True(vm.IsEmpty);
            Shots.Shot(screens.Last!, "outputs-no-ndi-en");
            screens.Last!.Close();
            window.Close();
        }
    }
}
