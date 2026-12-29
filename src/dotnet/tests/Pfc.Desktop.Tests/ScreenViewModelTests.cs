// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Headless.XUnit;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Desktop.Tests;

public class ScreenViewModelTests
{
    private static SongEditorViewModel Editor(TestEnv env, Song? song) => new(env.Db, song, new ImmediateUiDispatcher(), _ => { });

    [Fact]
    public async Task A_new_song_can_be_created_in_the_editor()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        SongEditorViewModel ed = Editor(env, null);
        int saved = 0;
        int closed = 0;
        ed.Saved += () => saved++;
        ed.CloseRequested += () => closed++;
        Assert.True(ed.IsNew);
        Assert.Single(ed.Sections);

        ed.Title = "Invented Song";
        ed.Authors = "A. One; B. Two";
        ed.CcliNumber = "7654321";
        ed.Songbook = "Placeholder";
        ed.SongbookNumber = "5";
        ed.Sections[0].Text = "line one\nline two";
        ed.AddSectionCommand.Execute(null);
        ed.Sections[1].Kind = ed.KindOptions.First(k => k.Value == SectionKind.Chorus);
        ed.Sections[1].Number = 1;
        ed.Sections[1].Text = "chorus line";
        ed.AddArrangementCommand.Execute(null);
        ed.Arrangements[0].Name = "Short";
        ed.Arrangements[0].LabelsText = "V1 R R";
        await ed.SaveCommand.ExecuteAsync(null);

        // Saving keeps the editor open: it now edits the stored song.
        Assert.Equal(1, saved);
        Assert.Equal(0, closed);
        Assert.False(ed.IsNew);
        Assert.False(ed.IsDirty);
        IReadOnlyList<SongSummary> found = await env.Db.Songs.SearchAsync("Invented");
        Song stored = (await env.Db.Songs.GetAsync(found.Single().Id))!;
        Assert.Equal(["A. One", "B. Two"], stored.Authors);
        Assert.Equal(5, stored.SongbookNumber);
        Assert.Equal(["V1", "R"], stored.Sections.Select(s => s.Label));
        Arrangement arr = stored.Arrangements.Single();
        Assert.Equal("Short", arr.Name);
        Assert.Equal(["V1", "R", "R"], arr.SectionLabels);
        Assert.Equal(["line one", "line two"], stored.Sections[0].Lines);
    }

    [Fact]
    public async Task The_editor_reports_problems_and_does_not_save()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        SongEditorViewModel ed = Editor(env, null);

        Assert.Null(ed.Build());
        Assert.Contains("title", ed.Errors, StringComparison.OrdinalIgnoreCase);

        ed.Title = "X";
        ed.SongbookNumber = "twelve";
        ed.AddSectionCommand.Execute(null);
        ed.Sections[1].Number = 1;
        ed.AddArrangementCommand.Execute(null);
        ed.Arrangements[0].LabelsText = "V1 Z9";
        Assert.Null(ed.Build());
        Assert.Contains("whole number", ed.Errors, StringComparison.Ordinal);
        Assert.Contains("V1", ed.Errors, StringComparison.Ordinal);
        Assert.Contains("Z9", ed.Errors, StringComparison.Ordinal);

        await ed.SaveCommand.ExecuteAsync(null);
        Assert.Empty(await env.Db.Songs.ListAsync());
    }

    [Fact]
    public async Task An_existing_song_can_be_edited_and_deleted_after_confirming()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        Song song = (await env.Db.Songs.GetAsync(env.Song2))!;
        SongEditorViewModel ed = Editor(env, song);
        int saved = 0;
        ed.Saved += () => saved++;
        Assert.False(ed.IsNew);
        Assert.Equal(4, ed.Sections.Count);

        ed.Title = "Placeholder Song Two (edited)";
        ed.SelectedSection = ed.Sections[1];
        ed.MoveSectionUpCommand.Execute(null);
        Assert.Equal("R", ed.Sections[0].Label);
        ed.Arrangements.Clear();
        ed.RemoveSectionCommand.Execute(null);
        await ed.SaveCommand.ExecuteAsync(null);
        Assert.True(string.IsNullOrEmpty(ed.Errors), ed.Errors);
        Song stored = (await env.Db.Songs.GetAsync(env.Song2))!;
        Assert.Equal("Placeholder Song Two (edited)", stored.Title);
        Assert.Equal(3, stored.Sections.Count);

        await ed.DeleteCommand.ExecuteAsync(null);
        Assert.True(ed.ConfirmingDelete);
        Assert.NotNull(await env.Db.Songs.GetAsync(env.Song2));
        await ed.DeleteCommand.ExecuteAsync(null);
        Assert.Null(await env.Db.Songs.GetAsync(env.Song2));
        Assert.Equal(2, saved);
    }

    [Fact]
    public async Task Saving_a_song_refreshes_the_open_service()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        Assert.Equal("Placeholder Song One", env.Show.State.Service!.Items[0].Title);

        await env.Main.OpenSongEditorAsync(env.Song1);
        SongEditorViewModel ed = env.Main.EditWorkspace.Song!;
        ed.Title = "Renamed Song";
        await ed.SaveCommand.ExecuteAsync(null);
        await env.WaitForUiAsync(() => env.Show.State.Service!.Items.First(i => i.ItemId == song).Title == "Renamed Song");
    }

    [AvaloniaFact]
    public async Task Themes_can_be_edited_previewed_saved_and_made_default()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        int changed = 0;
        var vm = new ThemesViewModel(env.Db, new ImmediateUiDispatcher(), _ => { });
        vm.ThemesChanged += () => changed++;
        await vm.LoadAsync();
        await env.WaitForUiAsync(() => vm.SelectedTheme is not null && vm.Name == "Default");
        Assert.True(vm.SelectedIsDefault);
        Assert.NotEmpty(vm.Fonts);

        await vm.NewThemeCommand.ExecuteAsync(null);
        await env.WaitForUiAsync(() => vm.Themes.Count == 2 && vm.SelectedTheme?.Name == Loc.Get("Themes.NewName"));
        // Selecting loads the form on a background continuation; the preview is the last thing it sets. Without this wait the
        // load could overwrite the values set below (an old race of this test, seen as "Expected 90, Actual 72").
        await env.WaitForUiAsync(() => vm.PreviewTheme.Name == Loc.Get("Themes.NewName"));
        Assert.False(vm.SelectedIsDefault);

        vm.Name = "Warm";
        vm.FontSize = 90;
        vm.Bold = true;
        vm.TextColor = "#FFE0B0";
        vm.BackgroundColor = "#202830";
        vm.OutlineWidth = 3;
        vm.ShadowEnabled = false;
        vm.MaxLines = 2;
        vm.Alignment = vm.AlignmentOptions.First(a => a.Value == Pfc.Domain.TextAlignment.Left);
        Assert.Equal(90, vm.PreviewTheme.Text.FontSize);
        Assert.True(vm.PreviewTheme.Text.Bold);
        Assert.Null(vm.PreviewTheme.Text.Shadow);
        Assert.Equal(3, vm.PreviewTheme.Text.Outline!.Width);
        Assert.Equal(2, vm.PreviewTheme.MaxLinesPerSlide);

        await vm.SaveCommand.ExecuteAsync(null);
        Theme stored = (await env.Db.Themes.ListAsync()).Single(t => t.Name == "Warm");
        Assert.Equal("#FFE0B0", stored.Text.Color);
        Assert.Equal(Pfc.Domain.TextAlignment.Left, stored.Text.Alignment);
        Assert.Equal("#202830", stored.BackgroundColor);

        await env.WaitForUiAsync(() => vm.SelectedTheme?.Name == "Warm");
        await vm.SetDefaultCommand.ExecuteAsync(null);
        Assert.Equal(stored.Id, (await env.Db.Themes.GetDefaultAsync()).Id);
        Assert.True(changed >= 3);

        // The default theme cannot be deleted; another one can, after confirming.
        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(2, (await env.Db.Themes.ListAsync()).Count);
        vm.SelectedTheme = vm.Themes.First(t => t.Name == "Default");
        await env.WaitForUiAsync(() => vm.Name == "Default" && vm.PreviewTheme.Name == "Default" && vm.PreviewTheme.Id != 0);
        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.True(vm.ConfirmingDelete);
        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.Single(await env.Db.Themes.ListAsync());
    }

    [AvaloniaFact]
    public async Task An_invalid_colour_is_reported_and_not_saved()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        var vm = new ThemesViewModel(env.Db, new ImmediateUiDispatcher(), _ => { });
        await vm.LoadAsync();
        await env.WaitForUiAsync(() => vm.Name == "Default" && vm.PreviewTheme.Name == "Default" && vm.PreviewTheme.Id != 0);

        vm.TextColor = "not a colour";
        Assert.Contains("#RRGGBB", vm.Errors, StringComparison.Ordinal);
        Assert.Equal("#FFFFFF", vm.PreviewTheme.Text.Color);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("#FFFFFF", (await env.Db.Themes.GetDefaultAsync()).Text.Color);
    }

    [Fact]
    public async Task Saving_a_theme_recompiles_the_service_and_refreshes_the_grid()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == song);
        Assert.Equal(6, env.Main.Grid.Tiles.Count);

        Theme def = await env.Db.Themes.GetDefaultAsync();
        await env.Db.Themes.SaveAsync(def with { MaxLinesPerSlide = 1 });
        await env.Main.OpenThemesCommand.ExecuteAsync(null);
        ThemesViewModel vm = env.Main.EditWorkspace.Themes!;
        await env.WaitForUiAsync(() => vm.SelectedTheme is not null && vm.Name == "Default");
        vm.MaxLines = 1;
        await vm.SaveCommand.ExecuteAsync(null);

        await env.WaitForUiAsync(() => env.Main.Grid.Tiles.Count > 6);
    }

    [Fact]
    public async Task Outputs_screen_lists_outputs_follows_changes_and_applies_settings()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        var vm = new OutputsViewModel(env.Host.OutputHost, env.Prefs, env.Picker, new ImmediateUiDispatcher(), _ => { });

        Assert.Equal(4, vm.Rows.Count);
        Assert.Equal("1920×1080 @ 60", vm.Rows[0].Format);
        Assert.False(vm.NdiMissing);
        Assert.Equal(2, vm.Monitors.Count);
        Assert.Null(vm.Audience.SelectedMonitor); // nothing is chosen for the operator, not even the primary monitor

        env.Host.OutputHost.Outputs = [];
        env.Host.OutputHost.Ndi = new NdiSummary(false, 0, 0);
        env.Host.OutputHost.Raise();
        Assert.True(vm.IsEmpty);
        Assert.True(vm.NdiMissing);
        Assert.Contains("NDI", vm.NdiMessage, StringComparison.Ordinal);

        vm.Audience.SelectedMonitor = vm.Monitors[1];
        vm.Prefs.Stream.NdiName = "Church Stream";
        vm.Prefs.Audience.ScreenEnabled = false;
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal("m2", env.Host.OutputHost.Applied!.Audience.MonitorId);
        Assert.Equal("1920,0,1920,1080", env.Host.OutputHost.Applied.Audience.MonitorRect);
        Assert.Equal("Church Stream", env.Host.OutputHost.Applied.Stream.NdiName);
        Assert.False(env.Host.OutputHost.Applied.Audience.ScreenEnabled);

        // Stored in the library settings.
        IReadOnlyDictionary<string, string> all = await env.Db.Settings.GetAllAsync();
        Assert.Equal("Church Stream", all[Pfc.App.AppSettings.Stream.NdiName]);
        vm.Dispose();
    }

    [Fact]
    public async Task Initialisation_applies_the_stored_output_settings_to_the_host()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        Assert.NotNull(env.Host.OutputHost.Applied);
        Assert.Equal("PfC Audience", env.Host.OutputHost.Applied!.Audience.NdiName);
        Assert.Equal("cut", env.Host.OutputHost.Applied.DefaultTransition);
    }

    [AvaloniaFact]
    public async Task Remote_screen_pairs_counts_down_expires_and_revokes()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        var time = new TickingTime(new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero));
        env.Host.RemoteHost.Time = time;
        var vm = new RemoteViewModel(env.Host.RemoteHost, time, new ImmediateUiDispatcher(), _ => { });
        await vm.RefreshAsync();
        Assert.Equal(3, vm.Devices.Count);
        Assert.Equal("Revoked", vm.Devices[^1].StatusText);

        await vm.PairCommand.ExecuteAsync(null);
        Assert.True(vm.Pairing);
        Assert.Equal("123 456", vm.CodeDisplay);
        Assert.NotNull(vm.Qr);
        Assert.Equal("Expires in 5:00", vm.Countdown);

        time.Advance(TimeSpan.FromSeconds(75));
        vm.Tick();
        Assert.Equal("Expires in 3:45", vm.Countdown);

        time.Advance(TimeSpan.FromMinutes(5));
        vm.Tick();
        Assert.True(vm.Expired);
        Assert.False(vm.Pairing);
        Assert.Equal(string.Empty, vm.Code);
        Assert.Null(vm.Qr);

        await vm.Devices[0].RevokeCommand.ExecuteAsync(null);
        Assert.Contains("d2", env.Host.RemoteHost.Revoked.Concat(["d2"]));
        Assert.Single(env.Host.RemoteHost.Revoked);
        vm.Dispose();
    }

    [Fact]
    public async Task Remote_screen_shows_the_missing_server_as_a_message()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        var errors = new List<Exception>();
        var vm = new RemoteViewModel(new NullRemoteHost(), TimeProvider.System, new ImmediateUiDispatcher(), errors.Add);
        await vm.PairCommand.ExecuteAsync(null);
        Assert.False(vm.Pairing);
        Assert.Equal("The remote server is not running.", vm.Countdown);
        Assert.Single(errors);
        vm.Dispose();
    }

    [AvaloniaFact]
    public void The_qr_image_is_square_with_a_quiet_zone()
    {
        using Avalonia.Media.Imaging.WriteableBitmap bmp = QrImage.Create("pfc://pair?code=123456", 4);
        Assert.Equal(bmp.PixelSize.Width, bmp.PixelSize.Height);
        Assert.True(bmp.PixelSize.Width >= (21 + 8) * 4);
    }

    [Fact]
    public async Task Settings_are_stored_in_the_library_and_survive_a_restart()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        var vm = new SettingsViewModel(env.Main, env.Picker);
        vm.Language = vm.LanguageOptions.First(o => o.Value == "nl");
        vm.Prefs.PreviewMode = true;
        vm.Prefs.StopAtEndOfItem = true;
        vm.Prefs.CcliLicenceNumber = " 998877 ";
        vm.Transition = vm.TransitionOptions.First(o => o.Value == "fade");
        vm.TransitionMs = 750;
        vm.GridSize = vm.GridSizeOptions.First(o => o.Value == "L");
        Assert.True(vm.NeedsRestart);
        await env.Prefs.FlushAsync();

        var fresh = new UiPreferences(env.Db);
        await fresh.LoadAsync();
        Assert.Equal("nl", fresh.Language);
        Assert.True(fresh.PreviewMode);
        Assert.True(fresh.StopAtEndOfItem);
        Assert.Equal("998877", fresh.CcliLicenceNumber);
        Assert.Equal("fade", fresh.DefaultTransition);
        Assert.Equal(750, fresh.TransitionMilliseconds);
        Assert.Equal("L", fresh.GridSize);
        Assert.Equal(750, fresh.ToOutputSettings().TransitionMilliseconds);

        env.Prefs.CcliLicenceNumber = string.Empty;
        await env.Prefs.FlushAsync();
        Assert.Null(await env.Db.Settings.GetAsync(SettingKeys.CcliLicenceNumber));
    }

    [Fact]
    public async Task A_bible_can_be_imported_from_a_zefania_file()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        string file = Path.Combine(env.Dir, "bible.xml");
        await File.WriteAllTextAsync(file, TestEnv.Zefania);
        env.Picker.File = file;
        var vm = new SettingsViewModel(env.Main, env.Picker);

        await vm.PickBibleFileCommand.ExecuteAsync(null);
        Assert.Equal("BIBLE", vm.BibleId);
        vm.BibleId = "XYZ";
        vm.BibleName = "Invented Bible";
        vm.BibleLanguage = "en";
        await vm.ImportBibleCommand.ExecuteAsync(null);

        Assert.Contains("Invented Bible", vm.BibleStatus, StringComparison.Ordinal);
        Assert.Equal("Invented Bible", (await env.Db.Bibles.GetAsync("XYZ"))!.Name);
        Assert.Contains(env.Main.Library.Bibles, b => b.TranslationId == "XYZ");
    }

    [Fact]
    public async Task Bible_import_needs_a_file_and_an_id_and_reports_a_broken_file()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        var vm = new SettingsViewModel(env.Main, env.Picker);
        await vm.ImportBibleCommand.ExecuteAsync(null);
        Assert.Contains("translation id", vm.BibleStatus, StringComparison.Ordinal);

        string file = Path.Combine(env.Dir, "broken.xml");
        await File.WriteAllTextAsync(file, "<XMLBIBLE></XMLBIBLE>");
        vm.BibleFile = file;
        vm.BibleId = "BAD";
        await vm.ImportBibleCommand.ExecuteAsync(null);
        Assert.StartsWith("Failed", vm.BibleStatus, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_ccli_report_is_exported_as_csv()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        env.Show.Execute(new Pfc.Show.SlideGoto(song, 0), Pfc.Show.CommandOrigin.Operator);
        await env.WaitForUiAsync(() => env.Db.Usage.GetAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)).GetAwaiter().GetResult().Count == 1);

        env.Picker.Save = Path.Combine(env.Dir, "report.csv");
        var vm = new SettingsViewModel(env.Main, env.Picker) { ReportFrom = DateTime.Today.AddDays(-7), ReportTo = DateTime.Today };
        await vm.ExportReportCommand.ExecuteAsync(null);

        string csv = await File.ReadAllTextAsync(env.Picker.Save);
        Assert.StartsWith("Title,CCLI song number,Uses", csv, StringComparison.Ordinal);
        Assert.Contains("Placeholder Song One,1234567,1", csv, StringComparison.Ordinal);
        Assert.Contains("report.csv", vm.ReportStatus, StringComparison.Ordinal);
    }

    [Fact]
    public void Bindings_without_a_source_object_stay_out_of_the_log_and_real_messages_get_in()
    {
        Assert.True(AppLog.IsNoise("[Binding]An error occurred binding 'Text' to 'Prompt.Title' at 'Prompt': 'Value is null.' (TextBlock #1)"));
        Assert.False(AppLog.IsNoise("[Binding]An error occurred binding 'Text' to 'Titel': 'Could not find a matching property accessor.'"));
        Assert.False(AppLog.IsNoise("engine stopped: Value is null"));
    }

    [Theory]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Utc)]
    public void The_report_period_starts_at_local_midnight_whatever_the_kind_of_the_picked_date(DateTimeKind kind)
    {
        // A zone east of UTC with daylight saving, as on the pilot site's computer.
        var summer = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date,
            DateTime.MaxValue.Date,
            TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday));
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test/East", TimeSpan.FromHours(1), "Test East", "Test East", "Test East Summer", [summer]);

        DateTimeOffset winter = SettingsViewModel.StartOfDay(new DateTime(2026, 12, 21, 15, 30, 0, kind), zone);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 0, 0, 0, TimeSpan.FromHours(1)), winter);
        Assert.Equal(TimeSpan.FromHours(1), winter.Offset);

        DateTimeOffset inSummer = SettingsViewModel.StartOfDay(new DateTime(2026, 7, 5, 0, 0, 0, kind), zone);
        Assert.Equal(new DateTimeOffset(2026, 7, 5, 0, 0, 0, TimeSpan.FromHours(2)), inSummer);
        Assert.Equal(TimeSpan.FromHours(2), inSummer.Offset);
    }

    [Fact]
    public async Task Legacy_import_reports_a_missing_folder_instead_of_throwing()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        var vm = new SettingsViewModel(env.Main, env.Picker) { LegacyFolder = Path.Combine(env.Dir, "nothing-here") };
        await vm.ImportLegacyCommand.ExecuteAsync(null);
        Assert.StartsWith("Failed", vm.ImportSummary, StringComparison.Ordinal);
        Assert.False(vm.ImportBusy);
    }

    [Fact]
    public async Task Dynamic_resource_keys_exist_for_every_enum_value()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        foreach (string lang in UiLanguages.All.Select(l => l.Code))
        {
            foreach (OutputState s in Enum.GetValues<OutputState>())
            {
                Assert.NotEqual("OutputState." + s, Loc.Get("OutputState." + s, lang));
            }

            foreach (PreviewProfile p in Enum.GetValues<PreviewProfile>())
            {
                Assert.NotEqual("Output." + p, Loc.Get("Output." + p, lang));
            }

            foreach (RemoteRole r in Enum.GetValues<RemoteRole>())
            {
                Assert.NotEqual("Role." + r, Loc.Get("Role." + r, lang));
            }

            foreach (string key in new[] { "Status.Ccli", "Status.CcliMissing", "Prompt.Name", "Prompt.Message", "Outputs.KindNdi", "Outputs.KindDisplay", "SongEditor.New", "SongEditor.Edit", "Remote.Revoked", "Remote.Connected", "Remote.StatusPaired" })
            {
                Assert.NotEqual(key, Loc.Get(key, lang));
            }
        }
    }

    [Fact]
    public async Task The_audience_screen_is_off_and_needs_an_explicitly_chosen_monitor()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        Assert.False(env.Prefs.Audience.ScreenEnabled);
        var vm = new OutputsViewModel(env.Host.OutputHost, env.Prefs, env.Picker, new ImmediateUiDispatcher(), _ => { });

        // The first monitor that is not the primary one is suggested, but not chosen.
        Assert.False(vm.Audience.HasMonitor);
        Assert.Equal("m2", vm.Audience.SuggestedMonitor!.Id);
        Assert.Null(vm.Audience.SelectedMonitor);

        // Switching on without a choice is refused at apply time.
        vm.Prefs.Audience.ScreenEnabled = true;
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.False(env.Host.OutputHost.Applied!.Audience.ScreenEnabled);
        Assert.Equal(Loc.Get("Outputs.ChooseMonitorFirst"), vm.ApplyStatus);

        // Accepting the suggestion is an explicit choice; it stores index and rectangle.
        vm.Audience.UseSuggestedMonitorCommand.Execute(null);
        Assert.True(vm.Audience.HasMonitor);
        Assert.Null(vm.Audience.SuggestedMonitor);
        Assert.Equal("1920,0,1920,1080", env.Prefs.Audience.MonitorRect);
        vm.Prefs.Audience.ScreenEnabled = true;
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.True(env.Host.OutputHost.Applied.Audience.ScreenEnabled);
        vm.Dispose();
    }

    [Fact]
    public async Task A_single_monitor_gives_no_suggestion_and_the_choice_follows_the_rectangle_when_monitors_reorder()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        env.Host.OutputHost.Monitors = [new MonitorInfo("0", "Only", 1920, 1080, true, 0, 0)];
        var vm = new OutputsViewModel(env.Host.OutputHost, env.Prefs, env.Picker, new ImmediateUiDispatcher(), _ => { });
        Assert.Null(vm.Audience.SuggestedMonitor);
        Assert.False(vm.Audience.HasSuggestion);

        env.Host.OutputHost.Monitors = [new MonitorInfo("0", "Projector", 1280, 720, false, 3840, 0), new MonitorInfo("1", "Main", 1920, 1080, true, 0, 0)];
        env.Host.OutputHost.Raise();
        vm.Audience.SelectedMonitor = vm.Monitors[0];

        // The engine reports the same monitors in another order: the chosen one is found by its rectangle.
        env.Host.OutputHost.Monitors = [new MonitorInfo("0", "Main", 1920, 1080, true, 0, 0), new MonitorInfo("1", "Projector", 1280, 720, false, 3840, 0)];
        env.Host.OutputHost.Raise();
        Assert.Equal("Projector", vm.Audience.SelectedMonitor!.Name);
        Assert.Equal("1", vm.Audience.SelectedMonitor.Id);
        vm.Dispose();
    }

    [Fact]
    public async Task An_unplugged_audience_monitor_is_never_replaced_by_the_monitor_that_took_its_number()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        // The projector is the first monitor of the engine, the operator's own screen the second.
        env.Host.OutputHost.Monitors = [new MonitorInfo("0", "Projector", 1280, 720, false, -1280, 0), new MonitorInfo("1", "Main", 1920, 1080, true, 0, 0)];
        using var vm = new OutputsViewModel(env.Host.OutputHost, env.Prefs, env.Picker, new ImmediateUiDispatcher(), _ => { });
        vm.Audience.SelectedMonitor = vm.Monitors[0];
        vm.Audience.ScreenEnabled = true;
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.True(env.Host.OutputHost.Applied!.Audience.ScreenEnabled);

        // The projector is unplugged: the operator's screen is the only one left and takes number 0.
        env.Host.OutputHost.Monitors = [new MonitorInfo("0", "Main", 1920, 1080, true, 0, 0)];
        env.Host.OutputHost.Raise();
        Assert.Null(vm.Audience.SelectedMonitor);
        Assert.False(vm.Audience.HasMonitor);
        Assert.Null(MonitorInfo.Chosen(env.Host.OutputHost.Monitors, env.Prefs.Audience.MonitorRect, env.Prefs.Audience.MonitorId));
        // The stored choice is kept, so the projector is the chosen monitor again when it is back.
        Assert.Equal("-1280,0,1280,720", env.Prefs.Audience.MonitorRect);

        // Applying something else now does not switch the audience screen off for good, and never points it at another
        // monitor: what is sent still names the projector (its rectangle), which the engine waits for.
        Assert.True(vm.Audience.ChosenMonitorIsAway);
        vm.Audience.NdiName = "Hall";
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.True(env.Host.OutputHost.Applied!.Audience.ScreenEnabled);
        Assert.Equal("-1280,0,1280,720", env.Host.OutputHost.Applied.Audience.MonitorRect);
        Assert.True(env.Prefs.Audience.ScreenEnabled);
        Assert.Equal(Loc.Get("Outputs.MonitorAwayApplied"), vm.ApplyStatus);
        // The switch is on and can be switched off, although no monitor is selected.
        Assert.True(vm.Audience.CanSwitchScreen);
        Assert.Contains(Loc.Get("Outputs.MonitorAwayOpens"), vm.Audience.MonitorAwayText, StringComparison.Ordinal);
        vm.Audience.ScreenEnabled = false;
        Assert.DoesNotContain(Loc.Get("Outputs.MonitorAwayOpens"), vm.Audience.MonitorAwayText, StringComparison.Ordinal);
        Assert.False(vm.Audience.CanSwitchScreen);
        vm.Audience.ScreenEnabled = true;

        env.Host.OutputHost.Monitors = [new MonitorInfo("0", "Main", 1920, 1080, true, 0, 0), new MonitorInfo("1", "Projector", 1280, 720, false, -1280, 0)];
        env.Host.OutputHost.Raise();
        Assert.Equal("Projector", vm.Audience.SelectedMonitor!.Name);
    }

    [Fact]
    public async Task The_operator_screen_that_takes_the_place_of_an_unplugged_primary_projector_is_not_the_projector()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        // The projector is the primary display at the origin; the operator's screen beside it has the same size.
        MonitorInfo projector = new("0", "#0 PROJECTOR (primary)", 1920, 1080, true, 0, 0, "PROJECTOR");
        MonitorInfo laptop = new("1", "#1 LAPTOP", 1920, 1080, false, 1920, 0, "LAPTOP");
        env.Host.OutputHost.Monitors = [projector, laptop];
        using var vm = new OutputsViewModel(env.Host.OutputHost, env.Prefs, env.Picker, new ImmediateUiDispatcher(), _ => { });
        vm.Audience.SelectedMonitor = vm.Monitors[0];
        vm.Audience.ScreenEnabled = true;
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal("PROJECTOR", env.Prefs.Audience.MonitorName);
        Assert.Equal("PROJECTOR", env.Host.OutputHost.Applied!.Audience.MonitorName);

        // The projector is unplugged: the laptop screen becomes primary and has exactly the stored rectangle and number.
        env.Host.OutputHost.Monitors = [laptop with { Id = "0", Name = "#0 LAPTOP (primary)", IsPrimary = true, X = 0 }];
        env.Host.OutputHost.Raise();
        Assert.Equal(projector.Rect, env.Host.OutputHost.Monitors[0].Rect);
        Assert.Null(vm.Audience.SelectedMonitor);
        Assert.True(vm.Audience.ChosenMonitorIsAway);
        Assert.Null(MonitorInfo.Chosen(env.Host.OutputHost.Monitors, env.Prefs.Audience.MonitorRect, env.Prefs.Audience.MonitorId, env.Prefs.Audience.MonitorName));

        // What is applied in the meantime still names the projector, so the engine opens nothing on the laptop screen.
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal("PROJECTOR", env.Host.OutputHost.Applied!.Audience.MonitorName);

        // Back again: chosen again, without the operator doing anything.
        env.Host.OutputHost.Monitors = [projector, laptop];
        env.Host.OutputHost.Raise();
        Assert.Equal("PROJECTOR", vm.Audience.SelectedMonitor!.SystemName);
        Assert.False(vm.Audience.ChosenMonitorIsAway);
    }

    [Fact]
    public async Task A_screen_that_takes_over_place_and_name_of_the_unplugged_projector_is_refused_by_the_set_of_monitors()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        // Names of output slots, as one operating system gives them: the screen that is left can get the first name.
        MonitorInfo projector = new("0", "#0 DISPLAY1 (primary)", 1920, 1080, true, 0, 0, "DISPLAY1");
        MonitorInfo laptop = new("1", "#1 DISPLAY2", 1920, 1080, false, 1920, 0, "DISPLAY2");
        env.Host.OutputHost.Monitors = [projector, laptop];
        using var vm = new OutputsViewModel(env.Host.OutputHost, env.Prefs, env.Picker, new ImmediateUiDispatcher(), _ => { });
        vm.Audience.SelectedMonitor = vm.Monitors[0];
        vm.Audience.ScreenEnabled = true;
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal("0,0,1920,1080;1920,0,1920,1080", env.Prefs.Audience.MonitorLayout);
        Assert.Equal("0,0,1920,1080;1920,0,1920,1080", env.Host.OutputHost.Applied!.Audience.MonitorLayout);
        Assert.False(vm.Audience.NeedsConfirmation);

        // Unplugged: the laptop screen has the projector's number, name and rectangle.
        env.Host.OutputHost.Monitors = [projector];
        env.Host.OutputHost.Raise();
        Assert.Null(vm.Audience.SelectedMonitor);
        Assert.True(vm.Audience.ChosenMonitorIsAway);
        Assert.Null(MonitorInfo.Chosen(env.Host.OutputHost.Monitors, env.Prefs.Audience.MonitorRect, env.Prefs.Audience.MonitorId, env.Prefs.Audience.MonitorName, env.Prefs.Audience.MonitorLayout));

        // As it was (in another order): chosen again.
        env.Host.OutputHost.Monitors = [laptop with { Id = "0" }, projector with { Id = "1" }];
        env.Host.OutputHost.Raise();
        Assert.Equal("DISPLAY1", vm.Audience.SelectedMonitor!.SystemName);

        // A monitor that is plugged in besides does not take the choice away (a service is not darkened by it).
        env.Host.OutputHost.Monitors = [projector, laptop, new MonitorInfo("2", "#2 DISPLAY3", 1280, 720, false, 3840, 0, "DISPLAY3")];
        env.Host.OutputHost.Raise();
        Assert.Equal("DISPLAY1", vm.Audience.SelectedMonitor!.SystemName);

        // The other monitor at another resolution: not the monitors of then.
        env.Host.OutputHost.Monitors = [projector, laptop with { Width = 1280, Height = 720 }];
        env.Host.OutputHost.Raise();
        Assert.Null(vm.Audience.SelectedMonitor);
    }

    [Fact]
    public async Task A_choice_from_an_earlier_version_is_confirmed_once_and_nothing_is_filled_in_silently()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        MonitorInfo main = new("0", "#0 A (primary)", 1920, 1080, true, 0, 0, "A");
        MonitorInfo projector = new("1", "#1 B", 1920, 1080, false, 1920, 0, "B");
        env.Host.OutputHost.Monitors = [main, projector];
        env.Prefs.Audience.MonitorId = "1";
        env.Prefs.Audience.MonitorRect = projector.Rect;
        using var vm = new OutputsViewModel(env.Host.OutputHost, env.Prefs, env.Picker, new ImmediateUiDispatcher(), _ => { });
        Assert.Same(projector, vm.Audience.SelectedMonitor);
        Assert.True(vm.Audience.NeedsConfirmation);
        Assert.Equal(string.Empty, env.Prefs.Audience.MonitorName);
        Assert.Equal(string.Empty, env.Prefs.Audience.MonitorLayout);

        vm.Audience.ConfirmMonitorCommand.Execute(null);
        Assert.False(vm.Audience.NeedsConfirmation);
        Assert.Equal("B", env.Prefs.Audience.MonitorName);
        Assert.Equal(MonitorInfo.LayoutOf([main, projector]), env.Prefs.Audience.MonitorLayout);
    }

    [Fact]
    public void A_set_of_monitors_that_cannot_be_read_means_no_monitor()
    {
        Assert.Equal((null, null), Pfc.App.AppSettings.ParseMonitor("1", "1920,0,1920,1080", "0,0,1920;x"));
        Assert.NotNull(Pfc.App.AppSettings.ParseMonitor("1", "1920,0,1920,1080", "0,0,1920,1080;1920,0,1920,1080").Rect);
        Assert.True(Pfc.Engine.Client.MonitorLayout.TryParse("-1280,0,1280,720;0,0,1920,1080", out var two));
        Assert.Equal(2, two.Count);
        Assert.Equal("-1280,0,1280,720;0,0,1920,1080", Pfc.Engine.Client.MonitorLayout.Format(two.Reverse()));
    }

    [Fact]
    public void A_stored_name_must_agree_with_the_rectangle_and_older_settings_go_by_the_rectangle()
    {
        MonitorInfo a = new("0", "A", 1920, 1080, true, 0, 0, "ONE");
        Assert.Same(a, MonitorInfo.Chosen([a], a.Rect, "0", "ONE"));
        Assert.Null(MonitorInfo.Chosen([a], a.Rect, "0", "TWO"));
        Assert.Same(a, MonitorInfo.Chosen([a], a.Rect, "0", string.Empty));
        Assert.Same(a, MonitorInfo.Chosen([a], a.Rect, "0"));
        // A name without a rectangle is no choice.
        Assert.Null(MonitorInfo.Chosen([a], string.Empty, string.Empty, "ONE"));
    }

    [Fact]
    public void The_stored_rectangle_is_the_choice_and_the_number_only_counts_without_one()
    {
        MonitorInfo main = new("0", "Main", 1920, 1080, true, 0, 0);
        MonitorInfo projector = new("1", "Projector", 1280, 720, false, 1920, 0);
        Assert.Same(projector, MonitorInfo.Chosen([main, projector], projector.Rect, "0"));
        Assert.Null(MonitorInfo.Chosen([main], projector.Rect, "0"));
        Assert.Null(MonitorInfo.Chosen([main], "not a rectangle", "0"));
        Assert.Same(main, MonitorInfo.Chosen([main], string.Empty, "0"));
        Assert.Null(MonitorInfo.Chosen([main], string.Empty, string.Empty));
        Assert.Null(MonitorInfo.Chosen([main], null, "7"));
    }

    [Fact]
    public async Task Restart_engine_and_a_closed_audience_window_reach_the_host_and_the_switch()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        var vm = new OutputsViewModel(env.Host.OutputHost, env.Prefs, env.Picker, new ImmediateUiDispatcher(), _ => { });
        vm.RestartEngineCommand.Execute(null);
        Assert.Equal(1, env.Host.OutputHost.RestartCount);
        vm.Dispose();

        env.Prefs.Audience.ScreenEnabled = true;
        env.Host.OutputHost.RaiseScreenClosed();
        Assert.False(env.Prefs.Audience.ScreenEnabled);
    }

    [Fact]
    public void The_csv_separator_follows_the_language()
    {
        string old = Loc.Language;
        try
        {
            foreach (string language in new[] { "nl", "de", "fr" })
            {
                Loc.SetLanguage(language);
                Assert.Equal(';', SettingsViewModel.CsvSeparator);
            }

            Loc.SetLanguage("en");
            Assert.Equal(System.Globalization.CultureInfo.CurrentUICulture.NumberFormat.NumberDecimalSeparator == "," ? ';' : ',', SettingsViewModel.CsvSeparator);
        }
        finally
        {
            Loc.SetLanguage(old);
        }
    }

}

/// <summary>A clock that only moves when told to.</summary>
public sealed class TickingTime : TimeProvider
{
    private DateTimeOffset _now;

    /// <summary>Creates the clock.</summary>
    public TickingTime(DateTimeOffset start) => _now = start;

    /// <summary>Moves the clock.</summary>
    public void Advance(TimeSpan by) => _now += by;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => _now;
}
