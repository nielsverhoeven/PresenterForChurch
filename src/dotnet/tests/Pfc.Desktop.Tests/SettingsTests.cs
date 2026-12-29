// SPDX-License-Identifier: GPL-3.0-only
using System.Text.RegularExpressions;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Domain;

namespace Pfc.Desktop.Tests;

/// <summary>The settings window (work package UX5 of <c>design/07-ui-refresh.md</c>): pages, search, what applies when, imports.</summary>
public partial class SettingsTests
{
    private static string DesktopDir()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Join(dir, "Pfc.Desktop", "Pfc.Desktop.csproj")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        return Path.Join(dir ?? throw new InvalidOperationException("src/dotnet not found"), "Pfc.Desktop");
    }

    private static string View(SettingsPage page) => File.ReadAllText(Path.Join(DesktopDir(), SettingsIndex.Of(page).ViewFile));

    // ------------------------------------------------------------------ pages

    [Fact]
    public void There_is_one_index_entry_and_one_view_for_every_page()
    {
        Assert.Equal(Enum.GetValues<SettingsPage>(), SettingsIndex.Pages.Select(p => p.Page));
        string shell = File.ReadAllText(Path.Join(DesktopDir(), "Views", "SettingsView.axaml"));
        foreach (SettingsPageInfo info in SettingsIndex.Pages)
        {
            Assert.True(File.Exists(Path.Join(DesktopDir(), info.ViewFile)), info.ViewFile);
            Assert.Contains("ConverterParameter={x:Static vm:SettingsPage." + info.Page + "}", shell, StringComparison.Ordinal);
            Assert.Contains(Path.GetFileNameWithoutExtension(info.ViewFile) + " ", shell, StringComparison.Ordinal);
        }
    }

    /// <summary>Accept: every setting of version 0.1 is there. Each name is a binding of the old Settings, Outputs or Remote screen.</summary>
    [Theory]
    [InlineData(SettingsPage.General, "Language", "NeedsRestart", "Prefs.PreviewMode", "Prefs.StopAtEndOfItem")]
    [InlineData(SettingsPage.Slides, "Transition", "TransitionMs", "GridSize", "PickLogoCommand", "SectionColorRows")]
    [InlineData(SettingsPage.Outputs, "NdiMissing", "Rows", "ScreenEnabled", "CanSwitchScreen", "SelectedMonitor", "ConfirmMonitorCommand", "UseSuggestedMonitorCommand", "NdiEnabled", "NdiName", "RestartEngineCommand", "ApplyCommand", "ApplyStatus")]
    [InlineData(SettingsPage.Phones, "ServerLine", "SelectedRole", "PairCommand", "CodeDisplay", "Qr", "Countdown", "CancelPairingCommand", "Devices", "RevokeCommand", "Connected", "Attempts")]
    [InlineData(SettingsPage.Import, "LegacyFolder", "PickLegacyFolderCommand", "ImportSchedules", "ImportLegacyCommand", "ImportBusy", "ImportSummary", "OpenSongSelectCommand", "BibleFile", "PickBibleFileCommand", "BibleId", "BibleName", "BibleLanguage", "ImportBibleCommand", "BibleStatus")]
    [InlineData(SettingsPage.Ccli, "Prefs.CcliLicenceNumber", "ReportFrom", "ReportTo", "CsvNote", "ExportReportCommand", "ReportStatus")]
    [InlineData(SettingsPage.Logs, "LogFolder", "OpenLogFolderCommand")]
    public void Every_setting_of_version_0_1_is_on_a_page(SettingsPage page, params string[] bindings)
    {
        string view = View(page);
        foreach (string binding in bindings)
        {
            Assert.True(Regex.IsMatch(view, @"\{Binding !?" + Regex.Escape(binding) + @"[,}]"), $"{page}: no control is bound to {binding}");
        }
    }

    /// <summary>The search can only lead to a row that it knows: the index names every row of every page, and no row that is gone.</summary>
    [Fact]
    public void The_search_index_names_exactly_the_rows_of_every_page()
    {
        foreach (SettingsPageInfo info in SettingsIndex.Pages)
        {
            string view = View(info.Page);
            string[] titles = [.. RowTitle().Matches(view).Select(m => m.Groups[1].Value)];
            Assert.NotEmpty(titles);
            Assert.True(!titles.Except(info.RowKeys).Any(), $"{info.Page}: rows missing in SettingsIndex: " + string.Join(", ", titles.Except(info.RowKeys)));
            Assert.True(!info.RowKeys.Except(titles).Any(), $"{info.Page}: SettingsIndex names rows that are not on the page: " + string.Join(", ", info.RowKeys.Except(titles)));
            foreach (string key in info.RowKeys.Concat(info.ExtraKeys).Append(info.TitleKey))
            {
                Assert.NotEqual(key, Loc.Get(key, "en"));
            }
        }
    }

    [Fact]
    public async Task Opening_a_page_twice_shows_the_same_window_content_on_the_other_page()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await env.Main.OpenSettings(SettingsPage.Ccli);
        SettingsViewModel first = env.Main.Settings;
        first.SearchText = "ndi";
        await env.Main.OpenSettings(SettingsPage.Logs);
        Assert.Same(first, env.Screens.Shown[^1]);
        Assert.Equal(SettingsPage.Logs, first.CurrentPage);
        Assert.Equal(string.Empty, first.SearchText);
        Assert.Equal(SettingsIndex.Pages.Count, first.Pages.Count);
        Assert.Equal("Logs", first.CurrentTitle);
        Assert.Single(first.AllPages, p => p.IsSelected);
        Assert.True(first.AllPages.Single(p => p.Page == SettingsPage.Logs).IsSelected);

        first.AllPages.Single(p => p.Page == SettingsPage.Phones).SelectCommand.Execute(null);
        Assert.Equal(SettingsPage.Phones, first.CurrentPage);
    }

    // ------------------------------------------------------------------ search

    /// <summary>Accept: searching "NDI" or "taal" leads to the right page, in whatever language the window is.</summary>
    [Theory]
    [InlineData("en", "NDI", SettingsPage.Outputs)]
    [InlineData("en", "taal", SettingsPage.General)]
    [InlineData("nl", "taal", SettingsPage.General)]
    [InlineData("nl", "ndi", SettingsPage.Outputs)]
    [InlineData("de", "Sprache", SettingsPage.General)]
    [InlineData("fr", "téléphone", SettingsPage.Phones)]
    [InlineData("fr", "telephone", SettingsPage.Phones)]
    [InlineData("en", "beamer", SettingsPage.Outputs)]
    [InlineData("nl", "liturgie", SettingsPage.Import)]
    [InlineData("en", "licence", SettingsPage.Ccli)]
    [InlineData("en", "chorus", SettingsPage.Slides)]
    [InlineData("nl", "logbestanden", SettingsPage.Logs)]
    public async Task Searching_leads_to_the_right_page(string language, string query, SettingsPage expected)
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false, language: language);
        var vm = new SettingsViewModel(env.Main, env.Picker);
        SettingsPage start = expected == SettingsPage.Logs ? SettingsPage.General : SettingsPage.Logs;
        vm.Open(start);
        vm.SearchText = query;
        Assert.Equal(expected, vm.Pages[0].Page);
        Assert.Equal(expected, vm.CurrentPage);
        Assert.Equal(string.Empty, vm.SearchMessage);
        Assert.True(vm.Pages.Count < SettingsIndex.Pages.Count);
        Loc.SetLanguage("en");
    }

    [Fact]
    public async Task A_search_names_the_rows_it_found_and_says_so_when_there_is_nothing()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        var vm = new SettingsViewModel(env.Main, env.Picker);
        vm.SearchText = "taal";
        Assert.Equal(SettingsPage.General, vm.Pages[0].Page);
        Assert.Equal("Language", vm.Pages[0].Hits);

        vm.SearchText = "NDI";
        Assert.Contains("Over NDI", vm.Pages.Single(p => p.Page == SettingsPage.Outputs).Hits, StringComparison.Ordinal);

        // The open page stays when one of its own rows matches.
        vm.Open(SettingsPage.Import);
        vm.SearchText = "import";
        Assert.Equal(SettingsPage.Import, vm.CurrentPage);

        vm.SearchText = "qqqq";
        Assert.Empty(vm.Pages);
        // The start of a word counts: "ndi" is not found in "ending".
        vm.SearchText = "ndi";
        Assert.DoesNotContain(vm.Pages, p => p.Page == SettingsPage.Slides);
        vm.SearchText = "qqqq";
        Assert.Contains("qqqq", vm.SearchMessage, StringComparison.Ordinal);
        Assert.Equal(SettingsPage.Outputs, vm.CurrentPage);

        vm.ClearSearchCommand.Execute(null);
        Assert.Equal(SettingsIndex.Pages.Count, vm.Pages.Count);
        Assert.All(vm.Pages, p => Assert.False(p.HasHits));
    }

    /// <summary>Settings of a version that knew only the audience screen keep working, and what is new is as it always was: over NDI, on no screen.</summary>
    [Fact]
    public async Task Output_settings_of_an_earlier_version_keep_working()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        foreach ((string key, string value) in new[]
        {
            ("outputs.audience_enabled", "1"), ("outputs.audience_monitor", "1"), ("outputs.audience_monitor_rect", "1920,0,1920,1080"),
            ("outputs.audience_monitor_name", "HDMI-1"), ("outputs.audience_monitor_layout", "0,0,1920,1080;1920,0,1920,1080"),
            ("outputs.ndi_audience", "Hall"), ("outputs.ndi_stream", "Camera text"), ("outputs.ndi_stage", "Band"),
        })
        {
            await env.Db.Settings.SetAsync(key, value);
        }

        var prefs = new Pfc.Desktop.Services.UiPreferences(env.Db, ex => throw ex);
        await prefs.LoadAsync();
        OutputSettings s = prefs.ToOutputSettings();
        Assert.Equal(new OutputRouteSettings("Hall", true, true, "1", "1920,0,1920,1080", "HDMI-1", "0,0,1920,1080;1920,0,1920,1080"), s.Audience);
        Assert.Equal(new OutputRouteSettings("Camera text"), s.Stream);
        Assert.Equal(new OutputRouteSettings("Band"), s.Stage);

        // What is changed now is there after a restart, also in the settings that the application itself reads.
        prefs.Stage.NdiEnabled = false;
        prefs.Stage.MonitorId = "0";
        prefs.Stage.MonitorRect = "-1280,0,1280,720";
        prefs.Stage.ScreenEnabled = true;
        await prefs.FlushAsync();
        var again = new Pfc.Desktop.Services.UiPreferences(env.Db, ex => throw ex);
        await again.LoadAsync();
        Assert.Equal(prefs.ToOutputSettings(), again.ToOutputSettings());
        Pfc.App.AppOutputSettings app = await Pfc.App.AppSettings.LoadOutputSettingsAsync(env.Db);
        Assert.Equal((false, true, 0, "Band"), (app.Stage.NdiEnabled, app.Stage.ScreenEnabled, app.Stage.MonitorIndex, app.Stage.NdiName));
        Assert.Equal((true, true, "Hall"), (app.Audience.NdiEnabled, app.Audience.ScreenEnabled, app.Audience.NdiName));
    }

    /// <summary>A monitor shows one output: with two on the same one Apply sends nothing until the operator solved it.</summary>
    [Fact]
    public async Task Two_outputs_on_one_monitor_are_not_applied()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        OutputsViewModel outputs = env.Main.Settings.Outputs;
        outputs.Audience.SelectedMonitor = outputs.Monitors[1];
        outputs.Audience.ScreenEnabled = true;
        await outputs.ApplyCommand.ExecuteAsync(null);
        Assert.False(outputs.HasConflict);

        // Choosing the monitor already warns; the switch makes it a conflict.
        outputs.Stage.SelectedMonitor = outputs.Monitors[1];
        Assert.True(outputs.Stage.HasConflict);
        Assert.False(outputs.HasConflict);
        outputs.Stage.ScreenEnabled = true;
        Assert.True(outputs.HasConflict);
        Assert.Contains("Audience", outputs.Stage.ConflictText, StringComparison.Ordinal);
        Assert.Contains("Stage", outputs.Audience.ConflictText, StringComparison.Ordinal);
        await outputs.ApplyCommand.ExecuteAsync(null);
        Assert.False(env.Host.OutputHost.Applied!.Stage.ScreenEnabled);
        Assert.True(outputs.HasPendingChanges);

        // Another monitor solves it, and both are sent.
        outputs.Stage.SelectedMonitor = outputs.Monitors[0];
        Assert.False(outputs.HasConflict);
        await outputs.ApplyCommand.ExecuteAsync(null);
        Assert.True(env.Host.OutputHost.Applied!.Stage.ScreenEnabled);
        Assert.Equal("m1", env.Host.OutputHost.Applied.Stage.MonitorId);
        Assert.Equal("m2", env.Host.OutputHost.Applied.Audience.MonitorId);
        Assert.False(outputs.HasPendingChanges);
    }

    // ------------------------------------------------------------------ what applies when

    /// <summary>Settings apply at once, except the outputs, which keep Apply: a new transition never carries an output edit along.</summary>
    [Fact]
    public async Task A_transition_applies_at_once_and_leaves_output_edits_waiting_for_apply()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        SettingsViewModel vm = env.Main.Settings;
        OutputsViewModel outputs = vm.Outputs;
        Assert.False(outputs.HasPendingChanges);
        Assert.False(env.Host.OutputHost.Applied!.Audience.ScreenEnabled);

        outputs.Audience.SelectedMonitor = outputs.Monitors[1];
        outputs.Audience.ScreenEnabled = true;
        outputs.Stream.NdiName = "Invented stream";
        Assert.True(outputs.HasPendingChanges);
        Assert.True(env.Prefs.Audience.ScreenEnabled);

        vm.Transition = vm.TransitionOptions.First(o => o.Value == "fade");
        vm.TransitionMs = 900;
        await vm.SlideSettingsAppliedAsync();
        Hosting.OutputSettings atOnce = env.Host.OutputHost.Applied!;
        Assert.Equal("fade", atOnce.DefaultTransition);
        Assert.Equal(900, atOnce.TransitionMilliseconds);
        Assert.False(atOnce.Audience.ScreenEnabled);
        Assert.Null(atOnce.Audience.MonitorId);
        Assert.Equal("PfC Stream", atOnce.Stream.NdiName);
        Assert.True(outputs.HasPendingChanges);

        await outputs.ApplyCommand.ExecuteAsync(null);
        Hosting.OutputSettings applied = env.Host.OutputHost.Applied!;
        Assert.True(applied.Audience.ScreenEnabled);
        Assert.Equal("m2", applied.Audience.MonitorId);
        Assert.Equal("Invented stream", applied.Stream.NdiName);
        Assert.Equal("fade", applied.DefaultTransition);
        Assert.False(outputs.HasPendingChanges);

        // Undoing an edit by hand leaves nothing waiting.
        outputs.Stage.NdiName = "Other";
        Assert.True(outputs.HasPendingChanges);
        outputs.Stage.NdiName = "PfC Stage";
        Assert.False(outputs.HasPendingChanges);
    }

    [Fact]
    public async Task An_output_that_changes_outside_the_page_is_not_put_back_by_a_setting_that_applies_at_once()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        SettingsViewModel vm = env.Main.Settings;
        OutputsViewModel outputs = vm.Outputs;
        outputs.Audience.SelectedMonitor = outputs.Monitors[1];
        outputs.Audience.ScreenEnabled = true;
        await outputs.ApplyCommand.ExecuteAsync(null);
        Assert.True(env.Host.OutputHost.Applied!.Audience.ScreenEnabled);

        // An edit waits; meanwhile the operator closes the audience window on the engine side (Esc), which switches the preference off.
        outputs.Audience.NdiName = "Invented audience";
        env.Host.OutputHost.RaiseScreenClosed();
        Assert.False(env.Prefs.Audience.ScreenEnabled);
        Assert.False(outputs.Audience.ScreenEnabled);

        env.Picker.File = Path.Combine(env.Dir, "logo.png");
        await vm.PickLogoCommand.ExecuteAsync(null);
        await vm.SlideSettingsAppliedAsync();
        Hosting.OutputSettings atOnce = env.Host.OutputHost.Applied!;
        Assert.Equal(env.Picker.File, atOnce.LogoImagePath);
        Assert.False(atOnce.Audience.ScreenEnabled);
        Assert.Equal("PfC Audience", atOnce.Audience.NdiName);
        Assert.True(vm.HasLogo);

        vm.RemoveLogoCommand.Execute(null);
        await vm.SlideSettingsAppliedAsync();
        Assert.Null(env.Host.OutputHost.Applied!.LogoImagePath);
        Assert.False(vm.HasLogo);
        Assert.Equal(Loc.Get("Outputs.NoLogo"), vm.LogoHelp);
    }

    /// <summary>Review finding: a waiting "off" plus the engine closing the audience window must not let a new fade duration open it again.</summary>
    [Fact]
    public async Task A_waiting_edit_and_a_window_closed_on_the_engine_side_never_reopen_the_audience_screen()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        SettingsViewModel vm = env.Main.Settings;
        OutputsViewModel outputs = vm.Outputs;
        outputs.Audience.SelectedMonitor = outputs.Monitors[1];
        outputs.Audience.ScreenEnabled = true;
        await outputs.ApplyCommand.ExecuteAsync(null);
        Assert.True(env.Host.OutputHost.Applied!.Audience.ScreenEnabled);

        outputs.Audience.ScreenEnabled = false;
        Assert.True(outputs.HasPendingChanges);
        env.Host.OutputHost.RaiseScreenClosed();
        Assert.False(outputs.HasPendingChanges);

        vm.TransitionMs = 650;
        await vm.SlideSettingsAppliedAsync();
        Assert.Equal(650, env.Host.OutputHost.Applied!.TransitionMilliseconds);
        Assert.False(env.Host.OutputHost.Applied!.Audience.ScreenEnabled);
    }

    /// <summary>Review finding: Apply and a setting that applies at once, asked right after each other, end with what Apply asked for.</summary>
    [Fact]
    public async Task Apply_followed_at_once_by_a_new_transition_keeps_what_was_applied()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        SettingsViewModel vm = env.Main.Settings;
        OutputsViewModel outputs = vm.Outputs;
        outputs.Audience.SelectedMonitor = outputs.Monitors[1];
        outputs.Audience.ScreenEnabled = true;
        await outputs.ApplyCommand.ExecuteAsync(null);

        outputs.Audience.ScreenEnabled = false;
        Task apply = outputs.ApplyCommand.ExecuteAsync(null);
        Assert.False(outputs.HasPendingChanges);
        vm.TransitionMs = 700;
        // An edit after the click is not part of that Apply and waits.
        outputs.Stage.NdiName = "Invented stage";
        await apply;
        await vm.SlideSettingsAppliedAsync();
        Hosting.OutputSettings last = env.Host.OutputHost.Applied!;
        Assert.False(last.Audience.ScreenEnabled);
        Assert.Equal(700, last.TransitionMilliseconds);
        Assert.Equal("PfC Stage", last.Stage.NdiName);
        Assert.True(outputs.HasPendingChanges);
    }

    /// <summary>Review finding: the engine reporting its monitors again must not be taken for the operator choosing "no monitor".</summary>
    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task A_new_monitor_list_keeps_the_chosen_monitor_also_with_the_window_open()
    {
        (TestEnv env, Views.MainWindow window, Views.WindowScreenService screens) = await Shots.OpenAsync("en");
        await using (env)
        {
            await env.Main.OpenSettings(SettingsPage.Outputs);
            Shots.Settle();
            OutputsViewModel outputs = env.Main.Settings.Outputs;
            outputs.Audience.SelectedMonitor = outputs.Monitors[1];
            outputs.Audience.ScreenEnabled = true;
            await outputs.ApplyCommand.ExecuteAsync(null);
            Shots.Settle();

            env.Host.OutputHost.Monitors = [.. env.Host.OutputHost.Monitors, new Hosting.MonitorInfo("m3", "Third", 1280, 720, false, 3840, 0)];
            env.Host.OutputHost.Raise();
            Shots.Settle();
            Assert.Equal(3, outputs.Monitors.Count);
            Assert.Equal("m2", outputs.Audience.SelectedMonitor?.Id);
            Assert.Equal("m2", env.Prefs.Audience.MonitorId);
            Assert.True(env.Prefs.Audience.ScreenEnabled);
            Assert.False(outputs.HasPendingChanges);
            screens.Last!.Close();
            window.Close();
        }
    }

    /// <summary>Review finding: the window shows what the preferences are now, not what they were when it was first opened.</summary>
    [Fact]
    public async Task Opening_the_window_again_reads_the_preferences_again_without_applying_anything()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        SettingsViewModel vm = env.Main.Settings;
        await env.Main.OpenSettings(SettingsPage.Slides);
        Assert.Equal("M", vm.GridSize.Value);
        Hosting.OutputSettings? before = env.Host.OutputHost.Applied;

        env.Prefs.GridSize = "L";
        env.Prefs.SectionColorOverrides = SectionColors.WithOverride(string.Empty, SectionColorKind.Bridge, "#205080");
        await env.Main.OpenSettings(SettingsPage.Slides);
        await vm.SlideSettingsAppliedAsync();
        Assert.Equal("L", vm.GridSize.Value);
        Assert.Equal("#205080", vm.SectionColorRows.Single(r => r.Kind == SectionColorKind.Bridge).Text);
        Assert.Same(before, env.Host.OutputHost.Applied);
        Assert.False(vm.NeedsRestart);
    }

    // ------------------------------------------------------------------ section colours

    [Fact]
    public async Task Section_colours_are_stored_when_they_are_a_colour_and_can_go_back_to_the_design()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        var vm = new SettingsViewModel(env.Main, env.Picker);
        Assert.Equal(SectionColors.Kinds, vm.SectionColorRows.Select(r => r.Kind));
        SectionColorRowViewModel chorus = vm.SectionColorRows.Single(r => r.Kind == SectionColorKind.Chorus);
        Assert.Equal("Chorus", chorus.Name);
        Assert.False(chorus.IsCustom);

        chorus.Text = "#12";
        Assert.True(chorus.HasProblem);
        Assert.True(chorus.CanReset);
        Assert.Equal(string.Empty, env.Prefs.SectionColorOverrides);

        chorus.Text = "#205080";
        Assert.False(chorus.HasProblem);
        Assert.True(chorus.IsCustom);
        Assert.Equal("#205080", chorus.Effective);
        Assert.Equal("#205080", SectionColors.OverrideOf(env.Prefs.SectionColorOverrides, SectionColorKind.Chorus));

        // White text must stay readable on the bar.
        chorus.Text = "#ffee88";
        Assert.True(chorus.IsCustom);
        Assert.Equal(Loc.Get("Settings.Row.ColorTooLight"), chorus.Problem);

        chorus.ResetCommand.Execute(null);
        Assert.False(chorus.IsCustom);
        Assert.False(chorus.HasProblem);
        Assert.Equal(string.Empty, env.Prefs.SectionColorOverrides);

        await env.Prefs.FlushAsync();
        Assert.True(SectionColorRowViewModel.ContrastWithWhite("#000000") > 20);
        Assert.Equal(1, SectionColorRowViewModel.ContrastWithWhite("#FFFFFF"), 3);
    }

    // ------------------------------------------------------------------ imports and the closed window

    /// <summary>Accept: an import can run while the window is closed and reports the result.</summary>
    [Fact]
    public async Task An_import_that_ends_while_the_window_is_closed_reports_in_the_main_window()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        SettingsViewModel vm = env.Main.Settings;
        await env.Main.OpenSettings(SettingsPage.Import);
        string file = Path.Combine(env.Dir, "bible.xml");
        await File.WriteAllTextAsync(file, TestEnv.Zefania);
        vm.BibleFile = file;
        vm.BibleId = "XYZ";
        vm.BibleName = "Invented Bible";

        // While the window is open the page itself shows the result.
        vm.IsOpen = true;
        await vm.ImportBibleCommand.ExecuteAsync(null);
        Assert.Contains("Invented Bible", vm.BibleStatus, StringComparison.Ordinal);
        Assert.False(env.Main.HasSettingsNotice);

        // The window closes; the same view model goes on and reports to the main window.
        vm.IsOpen = false;
        vm.LegacyFolder = Path.Combine(env.Dir, "nothing-here");
        vm.ImportSchedules = true;
        await vm.ImportLegacyCommand.ExecuteAsync(null);
        Assert.False(vm.ImportBusy);
        Assert.True(env.Main.HasSettingsNotice);
        Assert.Equal(vm.ImportSummary, env.Main.SettingsNotice);

        vm.BibleId = "XY2";
        await vm.ImportBibleCommand.ExecuteAsync(null);
        Assert.Contains("Invented Bible", env.Main.SettingsNotice, StringComparison.Ordinal);
        Assert.NotNull(await env.Db.Bibles.GetAsync("XY2"));

        // "Show" opens the page with the result, which is still there, and removes the strip.
        int shown = env.Screens.Shown.Count;
        vm.CurrentPage = SettingsPage.General;
        await env.Main.ShowSettingsNoticePageCommand.ExecuteAsync(null);
        Assert.False(env.Main.HasSettingsNotice);
        Assert.Equal(shown + 1, env.Screens.Shown.Count);
        Assert.Same(vm, env.Screens.Shown[^1]);
        Assert.Equal(SettingsPage.Import, vm.CurrentPage);
        Assert.Contains("Invented Bible", vm.BibleStatus, StringComparison.Ordinal);
        Assert.True(vm.ImportSchedules);

        env.Main.ShowSettingsNotice(SettingsPage.Import, "x");
        env.Main.DismissSettingsNoticeCommand.Execute(null);
        Assert.False(env.Main.HasSettingsNotice);
    }

    [Fact]
    public async Task The_language_choice_and_the_import_of_services_are_still_there()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        var vm = new SettingsViewModel(env.Main, env.Picker);
        Assert.Equal([string.Empty, .. UiLanguages.All.Select(l => l.Code)], vm.LanguageOptions.Select(o => o.Value));
        Assert.Equal(string.Empty, vm.Language.Value);
        vm.Language = vm.LanguageOptions.First(o => o.Value == "de");
        Assert.True(vm.NeedsRestart);
        Assert.Equal("de", env.Prefs.Language);
        Assert.Contains("{Binding ImportSchedules}", View(SettingsPage.Import), StringComparison.Ordinal);
        Assert.Contains("{Binding Language}", View(SettingsPage.General), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_an_own_choice_the_app_follows_the_preferred_language_of_the_church()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        var vm = new SettingsViewModel(env.Main, env.Picker);
        Assert.False(vm.NeedsRestart);

        // A sync brings the language; it applies at the next start.
        env.Host.SyncHost.Set(new SyncStatus(Connected: true, PreferredLanguage: "nl"));
        Assert.Equal("nl", env.Prefs.EffectiveLanguage);
        Assert.True(vm.NeedsRestart);

        // The own choice of this computer goes first, and taking it back follows the church again.
        vm.Language = vm.LanguageOptions.First(o => o.Value == "en");
        Assert.False(vm.NeedsRestart);
        vm.Language = vm.LanguageOptions[0];
        Assert.True(vm.NeedsRestart);

        await env.Prefs.FlushAsync();
        await env.Db.Settings.SetAsync(Pfc.Sync.SyncSettingKeys.Language, "nl");
        var next = new UiPreferences(env.Db);
        await next.LoadAsync();
        Assert.Equal((string.Empty, "nl"), (next.Language, next.EffectiveLanguage));
    }

    [Fact]
    public async Task A_language_that_a_sync_brought_before_the_settings_window_opened_asks_for_a_restart()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        env.Host.SyncHost.Set(new SyncStatus(Connected: true, PreferredLanguage: "nl"));
        Assert.True(new SettingsViewModel(env.Main, env.Picker).NeedsRestart);
    }

    [GeneratedRegex(@"<s:SettingRow\b[^>]*?\bTitle=""\{res:T ([A-Za-z0-9.]+)\}""")]
    private static partial Regex RowTitle();
}
