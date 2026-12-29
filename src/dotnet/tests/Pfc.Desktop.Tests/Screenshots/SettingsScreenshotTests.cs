// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Pfc.Desktop.ViewModels;
using Pfc.Desktop.Views;
using Pfc.Desktop.Views.Settings;
using Pfc.Domain;
using Pfc.Show;

namespace Pfc.Desktop.Tests;

/// <summary>The settings window: General, Slides, Outputs, Phones, Import, CCLI and Logs in one window.</summary>
public class SettingsScreenshotTests
{
    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("nl")]
    [InlineData("de")]
    [InlineData("fr")]
    public async Task Every_page_of_the_settings_window_renders(string language)
    {
        (TestEnv env, MainWindow window, WindowScreenService screens) = await Shots.OpenAsync(language);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            env.Host.RemoteHost.Time = TimeProvider.System;
            env.Host.RemoteHost.ConnectedClients = [new Pfc.Desktop.Hosting.ConnectedClient("d1", "Tablet (minister)", RemoteRole.Remote, DateTimeOffset.UtcNow)];
            SettingsViewModel settings = env.Main.Settings;

            foreach (SettingsPage page in Enum.GetValues<SettingsPage>())
            {
                await env.Main.OpenSettings(page);
                Shots.Settle();
                // One window, whatever page is asked for.
                Assert.Single(screens.OpenWindows);
                Assert.Same(settings, screens.Last!.ScreenViewModel);
                Assert.True(settings.IsOpen);
                if (page == SettingsPage.Phones)
                {
                    await settings.Phones.PairCommand.ExecuteAsync(null);
                    Shots.Settle();
                    Assert.Equal("123 456", settings.Phones.CodeDisplay);
                    Assert.NotNull(settings.Phones.Qr);
                }

                if (page == SettingsPage.Slides)
                {
                    settings.SectionColorRows[1].Text = "#ffee88";
                }

                UserControl shown = Assert.Single(screens.Last!.GetVisualDescendants().OfType<UserControl>(), c => c.IsEffectivelyVisible && c.Parent is Panel && c.Parent.Parent is Grid && c is not SettingsView);
                Assert.EndsWith(Path.GetFileNameWithoutExtension(SettingsIndex.Of(page).ViewFile), shown.GetType().Name, StringComparison.Ordinal);
                Assert.Equal(settings.CurrentTitle, screens.Last!.FindDescendantOfType<SettingsView>()!.FindControl<TextBlock>("PageTitle")!.Text);
                Shots.Shot(screens.Last!, "settings-" + page.ToString().ToLowerInvariant() + "-" + language);
                if (page == SettingsPage.Slides)
                {
                    settings.SectionColorRows[1].ResetCommand.Execute(null);
                }
            }

            // The smallest size of the window, and a search.
            screens.Last!.Width = 720;
            screens.Last!.Height = 480;
            await env.Main.OpenSettings(SettingsPage.Outputs);
            Shots.Settle();
            Shots.Shot(screens.Last!, "settings-outputs-small-" + language);
            settings.SearchText = language == "en" ? "NDI" : "taal";
            Shots.Settle();
            Shots.Shot(screens.Last!, "settings-search-" + language);

            screens.Last!.Close();
            Shots.Settle();
            Assert.False(settings.IsOpen);
            Assert.Empty(screens.OpenWindows);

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
    public async Task Outputs_page_explains_a_missing_ndi_runtime()
    {
        (TestEnv env, MainWindow window, WindowScreenService screens) = await Shots.OpenAsync("en");
        await using (env)
        {
            env.Host.OutputHost.Outputs = [];
            env.Host.OutputHost.Ndi = new Pfc.Desktop.Hosting.NdiSummary(false, 0, 0);
            env.Main.OpenOutputsCommand.Execute(null);
            Shots.Settle();
            OutputsViewModel vm = env.Main.Settings.Outputs;
            Assert.Equal(SettingsPage.Outputs, env.Main.Settings.CurrentPage);
            Assert.True(vm.NdiMissing);
            Assert.True(vm.IsEmpty);
            Shots.Shot(screens.Last!, "settings-outputs-no-ndi-en");
            screens.Last!.Close();
            window.Close();
        }
    }

    /// <summary>The safety rule of the audience screen, seen from the window: the switch is dead until a monitor is chosen, and an edit shows that it waits for Apply.</summary>
    [AvaloniaFact]
    public async Task The_audience_switch_is_disabled_without_a_monitor_and_an_edit_waits_for_apply()
    {
        (TestEnv env, MainWindow window, WindowScreenService screens) = await Shots.OpenAsync("en");
        await using (env)
        {
            await env.Main.OpenSettings(SettingsPage.Outputs);
            Shots.Settle();
            OutputsView page = screens.Last!.FindDescendantOfType<OutputsView>()!;
            ToggleSwitch audience = page.GetVisualDescendants().OfType<ToggleSwitch>().First(s => s.Name == "ScreenSwitch");
            TextBlock pending = page.FindControl<TextBlock>("PendingNote")!;
            Assert.False(audience.IsEffectivelyEnabled);
            Assert.False(audience.IsChecked);
            Assert.False(pending.IsVisible);

            OutputsViewModel vm = env.Main.Settings.Outputs;
            vm.Audience.UseSuggestedMonitorCommand.Execute(null);
            Shots.Settle();
            Assert.True(audience.IsEffectivelyEnabled);
            audience.IsChecked = true;
            Shots.Settle();
            Assert.True(vm.Audience.ScreenEnabled);
            Assert.True(pending.IsVisible);
            Assert.False(env.Host.OutputHost.Applied!.Audience.ScreenEnabled);
            Shots.Shot(screens.Last!, "settings-outputs-pending-en");

            // The window closes and opens again: the edit still waits.
            screens.Last!.Close();
            Shots.Settle();
            await env.Main.OpenSettings(SettingsPage.Outputs);
            Shots.Settle();
            Assert.True(screens.Last!.FindDescendantOfType<OutputsView>()!.FindControl<TextBlock>("PendingNote")!.IsVisible);
            await vm.ApplyCommand.ExecuteAsync(null);
            Shots.Settle();
            Assert.True(env.Host.OutputHost.Applied!.Audience.ScreenEnabled);
            Assert.False(vm.HasPendingChanges);
            screens.Last!.Close();
            window.Close();
        }
    }

    /// <summary>Two outputs on one monitor: both say so, and the note next to Apply says that nothing is sent.</summary>
    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("nl")]
    public async Task Two_outputs_on_one_monitor_are_pointed_out(string language)
    {
        (TestEnv env, MainWindow window, WindowScreenService screens) = await Shots.OpenAsync(language);
        await using (env)
        {
            await env.Main.OpenSettings(SettingsPage.Outputs);
            OutputsViewModel vm = env.Main.Settings.Outputs;
            vm.Audience.SelectedMonitor = vm.Monitors[1];
            vm.Audience.ScreenEnabled = true;
            vm.Stream.NdiEnabled = false;
            Shots.Settle();
            OutputsView page = screens.Last!.FindDescendantOfType<OutputsView>()!;
            Shots.Shot(screens.Last!, "settings-outputs-audience-on-" + language);
            Assert.False(page.FindControl<TextBlock>("ConflictNote")!.IsVisible);
            vm.Stage.SelectedMonitor = vm.Monitors[1];
            vm.Stage.ScreenEnabled = true;
            Shots.Settle();
            Assert.True(page.FindControl<TextBlock>("ConflictNote")!.IsVisible);
            Assert.False(page.FindControl<TextBlock>("PendingNote")!.IsVisible);
            Assert.Equal([true, false, true], page.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Name == "ConflictText").Select(t => t.IsVisible));
            Shots.Shot(screens.Last!, "settings-outputs-conflict-" + language);
            screens.Last!.Close();
            window.Close();
        }
    }

    /// <summary>The side list is operated with Tab and Enter; the arrow keys and Space keep paging the live slides while the window is open.</summary>
    [AvaloniaFact]
    public async Task The_page_list_works_with_the_keyboard_and_the_live_keys_stay_live()
    {
        (TestEnv env, MainWindow window, WindowScreenService screens) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            await env.Main.OpenSettings(SettingsPage.General);
            Shots.Settle();
            ScreenWindow settingsWindow = screens.Last!;
            Button[] nav = [.. settingsWindow.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("settingsNav"))];
            Assert.Equal(SettingsIndex.Pages.Count, nav.Length);
            Assert.All(nav, b => Assert.True(b.Focusable));

            nav[4].Focus();
            settingsWindow.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            settingsWindow.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Shots.Settle();
            Assert.Equal(SettingsPage.Import, env.Main.Settings.CurrentPage);
            Assert.Contains("selected", nav[4].Classes);

            SlideRef? before = env.Show.State.Live;
            settingsWindow.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            Shots.Settle();
            Assert.NotEqual(before, env.Show.State.Live);
            Assert.Equal(SettingsPage.Import, env.Main.Settings.CurrentPage);

            settingsWindow.Close();
            window.Close();
        }
    }

    /// <summary>The result of an import that ended while the settings window was closed shows as a strip in the main window, at both window sizes.</summary>
    [AvaloniaTheory]
    [InlineData(1600, 900)]
    [InlineData(1000, 700)]
    public async Task The_result_of_an_import_shows_in_the_main_window(int width, int height)
    {
        (TestEnv env, MainWindow window, WindowScreenService screens) = await Shots.OpenAsync("nl", width, height);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            ImportNoticeView strip = window.FindDescendantOfType<ImportNoticeView>()!;
            Assert.False(strip.IsVisible);

            SettingsViewModel settings = env.Main.Settings;
            settings.LegacyFolder = Path.Combine(env.Dir, "nothing-here");
            await settings.ImportLegacyCommand.ExecuteAsync(null);
            Shots.Settle();
            Assert.True(strip.IsVisible);
            Assert.True(strip.Bounds.Height > 20);
            Shots.Shot(window, $"settings-notice-{width}-nl");

            env.Main.ShowSettingsNoticePageCommand.Execute(null);
            Shots.Settle();
            Assert.False(strip.IsVisible);
            Assert.Equal(SettingsPage.Import, settings.CurrentPage);
            Assert.Same(settings, screens.Last!.ScreenViewModel);
            screens.Last!.Close();
            window.Close();
        }
    }

    /// <summary>The rows with the number of song lines show what is stored and stay as they are when the window closes.</summary>
    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("nl")]
    public async Task Outputs_page_shows_the_song_lines_per_output(string language)
    {
        (TestEnv env, MainWindow window, WindowScreenService screens) = await Shots.OpenAsync(language);
        await using (env)
        {
            env.Prefs.SongLinesAudience = 4;
            env.Prefs.SongLinesStream = 2;
            env.Prefs.SongLinesStage = 0;
            await env.Main.OpenSettings(SettingsPage.Outputs);
            Shots.Settle();
            screens.Last!.Height = 1000;
            Shots.Shot(screens.Last!, "settings-song-lines-" + language);
            var shown = screens.Last!.GetVisualDescendants().OfType<ComboBox>().Select(c => c.SelectedItem).OfType<Choice<int?>>().Select(c => c.Value).ToList();
            Assert.Equal([4, 2, 0], shown);
            screens.Last!.Close();
            Shots.Settle();
            Assert.Equal(new Pfc.Domain.SongLines(4, 2, 0), env.Prefs.SongLines);
            window.Close();
        }
    }
}
