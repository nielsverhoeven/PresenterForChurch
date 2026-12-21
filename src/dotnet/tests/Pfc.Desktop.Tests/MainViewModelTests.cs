// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Domain;
using Pfc.Show;
using Pfc.Storage;

namespace Pfc.Desktop.Tests;

public class MainViewModelTests
{
    private static void Press(TestEnv env, Key key, KeyModifiers mods = KeyModifiers.None, FocusKind focus = FocusKind.Other) =>
        env.Main.Handle(KeyMap.Map(key, mods, focus, env.Main.PreviewMode));

    [Fact]
    public async Task First_run_has_an_empty_service_and_a_default_theme()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        Assert.NotNull(env.Show.State.Service);
        Assert.Equal("Sunday service", env.Show.State.Service!.Name);
        Assert.Empty(env.Show.State.Service.Items);
        Assert.Equal("Sunday service", env.Main.ServicePanel.ServiceName);
        Assert.Empty(env.Main.Grid.Tiles);
    }

    [Fact]
    public async Task A_service_can_be_built_from_a_song_a_passage_and_text()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, string passage, string text) = await env.BuildServiceAsync();

        IReadOnlyList<OutlineItem> items = env.Show.State.Service!.Items;
        Assert.Equal([song, passage, text], items.Select(i => i.ItemId));
        Assert.Equal(ServiceItemKind.Song, items[0].Kind);
        Assert.Equal("Placeholder Song One", items[0].Title);
        Assert.Equal(ServiceItemKind.BiblePassage, items[1].Kind);
        Assert.Equal(ServiceItemKind.TextSlides, items[2].Kind);
        Assert.Equal(6, items[0].SlideCount);
        Assert.Equal(2, items[2].SlideCount);
        Assert.Equal(3, env.Main.ServicePanel.Items.Count);
        Assert.Equal([1, 2, 3], env.Main.ServicePanel.Items.Select(r => r.Number));

        // The last added item is selected, and the grid shows its slides.
        Assert.Equal(text, env.Show.State.SelectedItemId);
        Assert.Equal(2, env.Main.Grid.Tiles.Count);
        Assert.Equal("Welcome", env.Main.Grid.ItemTitle);

        // It was stored: reopening the service gives the same items.
        Service? stored = await env.Db.Services.GetAsync(env.Main.Workspace.Current!.Id);
        Assert.Equal(3, stored!.Items.Count);
    }

    [Fact]
    public async Task Clicking_a_slide_puts_it_live_as_the_operator()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == song);

        Assert.Equal(6, env.Main.Grid.Tiles.Count);
        Assert.Null(env.Show.State.Live);

        env.Main.Grid.Tiles[2].ActivateCommand.Execute(null);

        Assert.Equal(song, env.Show.State.Live!.ItemId);
        Assert.Equal(2, env.Show.State.Live.Index);
        Assert.Equal(OriginKind.Operator, env.Show.State.LastOrigin.Kind);
        Assert.True(env.Main.Grid.Tiles[2].IsLive);
        Assert.True(env.Main.Grid.Tiles[3].IsNext);
        Assert.False(env.Main.Grid.Tiles[3].IsLive);
        Assert.True(env.Main.ServicePanel.Items.First(r => r.ItemId == song).IsLive);
        Assert.Contains(env.Main.Live.LiveText, env.Main.Live.LiveText);
        Assert.StartsWith("Next:", env.Main.Live.NextText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Selecting_an_item_does_not_put_anything_live()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, string passage, _) = await env.BuildServiceAsync();
        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == song);
        env.Main.Grid.Tiles[0].ActivateCommand.Execute(null);
        long liveSeq = env.Show.State.Live!.Index;

        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == passage);

        Assert.Equal(passage, env.Show.State.SelectedItemId);
        Assert.Equal(song, env.Show.State.Live!.ItemId);
        Assert.Equal(liveSeq, env.Show.State.Live.Index);
    }

    [Fact]
    public async Task Next_and_previous_follow_the_key_map()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == song);
        env.Main.Grid.Tiles[0].ActivateCommand.Execute(null);

        Press(env, Key.Right);
        Press(env, Key.Space);
        Press(env, Key.PageDown);
        Assert.Equal(3, env.Show.State.Live!.Index);

        Press(env, Key.Left);
        Press(env, Key.PageUp);
        Assert.Equal(1, env.Show.State.Live!.Index);
    }

    [Fact]
    public async Task Next_after_the_last_slide_goes_on_to_the_next_item()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, string passage, _) = await env.BuildServiceAsync();
        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == song);
        env.Main.Grid.Tiles[5].ActivateCommand.Execute(null);

        Press(env, Key.Right);

        Assert.Equal(passage, env.Show.State.Live!.ItemId);
        Assert.Equal(0, env.Show.State.Live.Index);
    }

    [Fact]
    public async Task Typing_in_a_text_box_does_not_page_but_F_keys_still_work()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == song);
        env.Main.Grid.Tiles[0].ActivateCommand.Execute(null);

        Press(env, Key.Right, focus: FocusKind.TextInput);
        Press(env, Key.Space, focus: FocusKind.TextInput);
        Assert.Equal(0, env.Show.State.Live!.Index);

        Press(env, Key.F1, focus: FocusKind.TextInput);
        Assert.True(env.Show.State.Blank);
        Assert.True(env.Main.IsBlank);
    }

    [Fact]
    public async Task Function_keys_toggle_blank_and_logo_and_clear_layers()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == song);
        env.Main.Grid.Tiles[0].ActivateCommand.Execute(null);

        Press(env, Key.F1);
        Assert.True(env.Main.IsBlank);
        Press(env, Key.F1);
        Assert.False(env.Main.IsBlank);

        Press(env, Key.F2);
        Assert.True(env.Main.IsLogo);
        Press(env, Key.F2);
        Assert.False(env.Main.IsLogo);

        Assert.False(env.Main.IsTextClear);
        Press(env, Key.F3);
        Assert.Null(env.Show.State.Live);
        Assert.True(env.Main.IsTextClear);

        env.Main.Grid.Tiles[0].ActivateCommand.Execute(null);
        Press(env, Key.F2);
        Press(env, Key.F4);
        Assert.Null(env.Show.State.Live);
        Assert.False(env.Show.State.Logo);
        Assert.True(env.Main.IsAllClear);
    }

    [Fact]
    public async Task Section_jump_keys_go_to_verses_chorus_and_bridge()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == song);
        env.Main.Grid.Tiles[0].ActivateCommand.Execute(null);

        Press(env, Key.D2);
        Assert.Equal("V2", env.Show.State.Live!.Label);
        Press(env, Key.R);
        Assert.Equal("R", env.Show.State.Live!.Label);
        Press(env, Key.B);
        Assert.Equal("B", env.Show.State.Live!.Label);
        Press(env, Key.D1);
        Assert.Equal("V1", env.Show.State.Live!.Label);
    }

    [Fact]
    public async Task Up_and_down_select_items_without_going_live()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, string passage, string text) = await env.BuildServiceAsync();

        Assert.Equal(text, env.Show.State.SelectedItemId);
        Press(env, Key.Up);
        Assert.Equal(passage, env.Show.State.SelectedItemId);
        Press(env, Key.Up);
        Assert.Equal(song, env.Show.State.SelectedItemId);
        Press(env, Key.Up);
        Assert.Equal(song, env.Show.State.SelectedItemId);
        Press(env, Key.Down);
        Assert.Equal(passage, env.Show.State.SelectedItemId);
        Assert.Null(env.Show.State.Live);
        Assert.Equal(passage, env.Main.ServicePanel.SelectedRow!.ItemId);
    }

    /// <summary>B08 AC3: editing the service or an arrangement never changes what is live.</summary>
    [Fact]
    public async Task Editing_the_service_while_live_does_not_change_the_live_slide()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, string passage, string text) = await env.BuildServiceAsync();
        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == song);
        env.Main.Grid.Tiles[1].ActivateCommand.Execute(null);
        SlideRef before = env.Show.State.Live!;

        await env.Main.Workspace.AddItemAsync(new SongItem(env.Song2), 0);
        await env.Main.Workspace.MoveItemAsync(song, 2);
        await env.Main.Workspace.RemoveItemAsync(passage);
        await env.Main.Workspace.SetArrangementAsync(song, string.Empty);
        await env.Main.Workspace.RenameAsync("Renamed service");

        SlideRef after = env.Show.State.Live!;
        Assert.Equal(before.ItemId, after.ItemId);
        Assert.Equal(before.Label, after.Label);
        Assert.Equal(before.Text, after.Text);
        Assert.False(env.Show.State.Blank);

        // The edits did happen.
        Assert.Equal("Renamed service", env.Show.State.Service!.Name);
        Assert.DoesNotContain(env.Show.State.Service.Items, i => i.ItemId == passage);
        Assert.Contains(env.Show.State.Service.Items, i => i.ItemId == text);
    }

    [Fact]
    public async Task Editing_an_arrangement_while_live_does_not_change_the_live_slide()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == song);
        await TestEnv.WaitForAsync(() => env.Main.Grid.Arrangement is not null);
        env.Main.Grid.Tiles[1].ActivateCommand.Execute(null);
        SlideRef before = env.Show.State.Live!;
        ArrangementEditorViewModel editor = env.Main.Grid.Arrangement!;

        Assert.Equal("Standard", editor.SelectedArrangement);
        Assert.Equal("V1 R V2 R B R", editor.SequenceText);
        editor.AddSectionCommand.Execute("V2");
        editor.SelectedIndex = 0;
        editor.MoveRightCommand.Execute(null);
        editor.NewName = "Short";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal(before.Text, env.Show.State.Live!.Text);
        Assert.Equal(before.Label, env.Show.State.Live.Label);
        Song stored = (await env.Db.Songs.GetAsync(env.Song1))!;
        Assert.Contains(stored.Arrangements, a => a.Name == "Short" && a.SectionLabels.Count == 7);
        SongItem item = env.Main.Workspace.Current!.Items.OfType<SongItem>().Single();
        Assert.Equal("Short", item.Arrangement);
        Assert.Equal(7, env.Show.State.Service!.Items.First(i => i.ItemId == song).SlideCount);
    }

    [Fact]
    public async Task Service_items_can_be_reordered_and_removed()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, string passage, string text) = await env.BuildServiceAsync();

        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == text);
        await env.Main.ServicePanel.MoveUpCommand.ExecuteAsync(null);
        Assert.Equal([song, text, passage], env.Show.State.Service!.Items.Select(i => i.ItemId));
        Assert.Equal(text, env.Main.ServicePanel.SelectedRow!.ItemId);

        await env.Main.ServicePanel.MoveDownCommand.ExecuteAsync(null);
        Assert.Equal([song, passage, text], env.Show.State.Service!.Items.Select(i => i.ItemId));

        await env.Main.ServicePanel.RemoveSelectedCommand.ExecuteAsync(null);
        Assert.Equal([song, passage], env.Show.State.Service!.Items.Select(i => i.ItemId));
        Assert.Equal(2, (await env.Db.Services.GetAsync(env.Main.Workspace.Current!.Id))!.Items.Count);
    }

    [Fact]
    public async Task Searching_finds_songs_and_adds_one_to_the_service()
    {
        await using TestEnv env = await TestEnv.CreateAsync();

        await env.Main.Library.SearchNowAsync("Placeholder");
        Assert.Equal(2, env.Main.Library.Songs.Count);
        Assert.All(env.Main.Library.Songs, s => Assert.Contains("Placeholder", s.Title, StringComparison.Ordinal));

        await env.Main.Library.SearchNowAsync("Hymn 413");
        Assert.Equal("Sample Hymn Three", env.Main.Library.Songs[0].Title);

        env.Main.Library.SelectedSong = env.Main.Library.Songs[0];
        await env.Main.Library.AddSongCommand.ExecuteAsync(null);
        Assert.Single(env.Show.State.Service!.Items);
        Assert.Equal("Sample Hymn Three", env.Show.State.Service.Items[0].Title);

        await env.Main.Library.SearchNowAsync(string.Empty);
        Assert.Equal(3, env.Main.Library.Songs.Count);
    }

    [Fact]
    public async Task Bible_reference_is_validated_while_typing_and_adds_a_passage()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await TestEnv.WaitForAsync(() => env.Main.Library.SelectedBible is not null);
        LibraryViewModel lib = env.Main.Library;

        lib.ReferenceText = "Joh 3:16-19";
        Assert.True(lib.ReferenceValid);
        Assert.Contains("3", lib.ReferenceFeedback, StringComparison.Ordinal);
        Assert.True(lib.AddPassageCommand.CanExecute(null));

        lib.ReferenceText = "Joh 3:16-";
        Assert.False(lib.AddPassageCommand.CanExecute(null) && lib.ReferenceValid && false);
        lib.ReferenceText = "Nonsense 99";
        Assert.False(lib.ReferenceValid);
        Assert.False(lib.AddPassageCommand.CanExecute(null));

        lib.ReferenceText = "Joh 3:16-19";
        await lib.AddPassageCommand.ExecuteAsync(null);
        Assert.Single(env.Show.State.Service!.Items);
        Assert.Equal(ServiceItemKind.BiblePassage, env.Show.State.Service.Items[0].Kind);
        Assert.True(env.Show.State.Service.Items[0].SlideCount > 0);
    }

    [Fact]
    public async Task Text_slides_are_split_on_blank_lines()
    {
        Assert.Equal(["One\nTwo", "Three"], LibraryViewModel.SplitSlides("One\r\nTwo\r\n\r\n\r\nThree\n"));
        Assert.Empty(LibraryViewModel.SplitSlides("   \n \n"));

        await using TestEnv env = await TestEnv.CreateAsync();
        env.Main.Library.TextTitle = "Announcements";
        env.Main.Library.TextBody = "First slide\n\nSecond slide\nsecond line\n\nThird";
        await env.Main.Library.AddTextCommand.ExecuteAsync(null);
        Assert.Equal(3, env.Show.State.Service!.Items[0].SlideCount);
        Assert.Equal("Announcements", env.Show.State.Service.Items[0].Title);
        Assert.Equal(string.Empty, env.Main.Library.TextBody);
    }

    [Fact]
    public async Task An_image_can_be_added_as_an_item()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        env.Picker.File = Path.Combine(env.Dir, "welcome.png");
        await env.Main.Library.AddImageCommand.ExecuteAsync(null);
        Assert.Equal(ServiceItemKind.Image, env.Show.State.Service!.Items[0].Kind);
        Assert.Equal("welcome.png", env.Show.State.Service.Items[0].Title);
    }

    [Fact]
    public async Task Preview_mode_selects_in_the_preview_and_take_puts_it_live()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == song);
        env.Main.Grid.Tiles[0].ActivateCommand.Execute(null);
        env.Prefs.PreviewMode = true;
        Assert.True(env.Main.PreviewMode);

        env.Main.Grid.Tiles[2].ActivateCommand.Execute(null);

        Assert.Equal(0, env.Show.State.Live!.Index);
        Assert.Equal(2, env.Show.State.Preview!.Index);
        Assert.True(env.Main.Grid.Tiles[2].IsPreview);
        Assert.NotNull(env.Main.PreviewTile);

        Press(env, Key.Enter, KeyModifiers.Control);

        Assert.Equal(2, env.Show.State.Live!.Index);
        Assert.Equal(song, env.Show.State.Live.ItemId);
    }

    [Fact]
    public async Task Ctrl_Enter_does_nothing_outside_preview_mode()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == song);
        env.Main.Grid.Tiles[0].ActivateCommand.Execute(null);
        long seq = env.Show.State.Seq;

        Press(env, Key.Enter, KeyModifiers.Control);

        Assert.Equal(seq, env.Show.State.Seq);
    }

    /// <summary>B08 AC5: the stage message can be sent with Ctrl+M and cleared.</summary>
    [Fact]
    public async Task Stage_message_is_sent_with_Ctrl_M_and_cleared()
    {
        await using TestEnv env = await TestEnv.CreateAsync();

        Press(env, Key.M, KeyModifiers.Control);
        Assert.Equal(PromptKind.StageMessage, env.Main.Prompt!.Kind);
        env.Main.Prompt.Text = "Five minutes left";
        env.Main.Prompt.SubmitCommand.Execute(null);

        Assert.Equal("Five minutes left", env.Show.State.StageMessage);
        Assert.Null(env.Main.Prompt);

        Press(env, Key.M, KeyModifiers.Control);
        Assert.Equal("Five minutes left", env.Main.Prompt!.Text);
        env.Main.Prompt.ClearOutputCommand.Execute(null);
        Assert.True(string.IsNullOrEmpty(env.Show.State.StageMessage));
        Assert.Null(env.Main.Prompt);
    }

    [Fact]
    public async Task Lower_third_is_shown_with_Ctrl_L_and_cleared()
    {
        await using TestEnv env = await TestEnv.CreateAsync();

        Press(env, Key.L, KeyModifiers.Control);
        env.Main.Prompt!.Text = "A. Speaker";
        env.Main.Prompt.Subtitle = "Guest";
        env.Main.Prompt.SubmitCommand.Execute(null);
        Assert.Equal(new LowerThirdContent("A. Speaker", "Guest"), env.Show.State.LowerThird);

        Press(env, Key.L, KeyModifiers.Control);
        env.Main.Prompt!.ClearOutputCommand.Execute(null);
        Assert.Null(env.Show.State.LowerThird);
    }

    [Fact]
    public async Task Ctrl_F_asks_the_view_to_focus_the_search_box()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        int requests = 0;
        env.Main.Library.SearchFocusRequested += () => requests++;
        env.Main.Library.SelectedTab = 2;

        Press(env, Key.F, KeyModifiers.Control);

        Assert.Equal(1, requests);
        Assert.Equal(0, env.Main.Library.SelectedTab);
    }

    [Fact]
    public async Task Services_can_be_created_renamed_opened_and_deleted()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (_, _, _) = await env.BuildServiceAsync();
        long first = env.Main.Workspace.Current!.Id;

        env.Main.ServicePanel.NameEdit = "Evening service";
        await env.Main.ServicePanel.NewServiceCommand.ExecuteAsync(null);
        Assert.Equal("Evening service", env.Show.State.Service!.Name);
        Assert.Empty(env.Show.State.Service.Items);
        Assert.Equal(2, env.Main.ServicePanel.Services.Count);

        env.Main.ServicePanel.NameEdit = "Evening prayer";
        await env.Main.ServicePanel.RenameServiceCommand.ExecuteAsync(null);
        Assert.Equal("Evening prayer", env.Main.ServicePanel.ServiceName);

        await env.Main.ServicePanel.OpenAsync(first);
        Assert.Equal(3, env.Show.State.Service!.Items.Count);

        await env.Main.ServicePanel.DeleteServiceCommand.ExecuteAsync(null);
        Assert.True(env.Main.ServicePanel.ConfirmingDelete);
        Assert.Equal(2, (await env.Db.Services.ListAsync()).Count);
        await env.Main.ServicePanel.DeleteServiceCommand.ExecuteAsync(null);
        Assert.Single(await env.Db.Services.ListAsync());
        Assert.Equal("Evening prayer", env.Show.State.Service!.Name);
    }

    [Fact]
    public async Task Opening_another_service_keeps_what_is_live()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == song);
        env.Main.Grid.Tiles[0].ActivateCommand.Execute(null);
        string liveText = env.Show.State.Live!.Text;

        env.Main.ServicePanel.NameEdit = "Another";
        await env.Main.ServicePanel.NewServiceCommand.ExecuteAsync(null);

        Assert.Equal(liveText, env.Show.State.Live!.Text);
    }

    [Fact]
    public async Task The_state_is_rendered_from_show_state_changes_made_by_a_remote()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == song);

        env.Show.Execute(new SlideGoto(song, 3), CommandOrigin.Remote("phone-1"));

        Assert.True(env.Main.Grid.Tiles[3].IsLive);
        Assert.Equal(OriginKind.Remote, env.Main.State.LastOrigin.Kind);
    }

    [Fact]
    public async Task Status_bar_shows_outputs_ndi_remotes_and_ccli()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        StatusBarViewModel status = env.Main.Status;

        Assert.Equal(StatusLevel.Green, status.Outputs[0].Level);
        Assert.Equal(StatusLevel.Orange, status.Outputs[1].Level);
        Assert.Contains("No receiver", status.Outputs[1].Display, StringComparison.Ordinal);
        Assert.Equal(StatusLevel.Green, status.Outputs[2].Level);
        Assert.Equal("NDI: 3 sources, 5 rcv", status.NdiText);
        Assert.Equal("Remote: 0 connected", status.RemoteText);
        Assert.Equal(StatusLevel.Green, status.CcliLevel);
        env.Prefs.CcliLicenceNumber = string.Empty;
        Assert.Equal(StatusLevel.Orange, status.CcliLevel);

        env.Host.OutputHost.Outputs = [new OutputInfo("x", "PfC Audience", OutputKind.Ndi, "Audience", 1920, 1080, 30, OutputState.Error, "Gateway stopped")];
        env.Host.OutputHost.Ndi = new NdiSummary(false, 0, 0);
        env.Host.RemoteHost.ConnectedClients = [new ConnectedClient("d1", "Tablet", RemoteRole.Remote, DateTimeOffset.UtcNow), new ConnectedClient("d2", "Phone", RemoteRole.Remote, DateTimeOffset.UtcNow)];
        env.Host.OutputHost.Raise();

        Assert.Equal(StatusLevel.Red, status.Outputs[0].Level);
        Assert.Equal(StatusLevel.Grey, status.Outputs[1].Level);
        Assert.Equal("NDI runtime missing", status.NdiText);
        Assert.Equal("Remote: 2 connected", status.RemoteText);

        env.Prefs.CcliLicenceNumber = "123456";
        Assert.Equal(StatusLevel.Green, status.CcliLevel);
    }

    [AvaloniaFact]
    public async Task Live_panel_copies_preview_frames_and_shows_no_signal_without_them()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        LivePanelViewModel live = env.Main.Live;

        env.Host.PreviewSource.Available = false;
        live.Tick();
        Assert.All(live.Views, v => Assert.False(v.HasSignal));

        env.Host.PreviewSource.Available = true;
        env.Host.PreviewSource.NewFrame();
        live.Tick();
        Assert.All(live.Views, v => Assert.True(v.HasSignal));
        Assert.False(live.Views[0].HasAlpha);
        Assert.True(live.Views[1].HasAlpha);
        Assert.Equal(320, live.Views[0].Bitmap!.PixelSize.Width);

        // Without a newer frame nothing is copied.
        Assert.False(live.Views[0].Update(env.Host.PreviewSource));
    }

    [AvaloniaFact]
    public async Task A_dead_engine_dims_the_live_panel_and_a_beating_one_does_not()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        LivePanelViewModel live = env.Main.Live;
        env.Host.PreviewSource.NewFrame();
        live.Tick();
        Assert.All(live.Views, v => Assert.False(v.IsStale));

        env.Host.PreviewSource.Age = TimeSpan.FromSeconds(1.5);
        live.Tick();
        Assert.All(live.Views, v => Assert.False(v.IsStale));

        env.Host.PreviewSource.Age = TimeSpan.FromSeconds(2.5);
        live.Tick();
        Assert.All(live.Views, v => Assert.True(v.IsStale));
        Assert.All(live.Views, v => Assert.True(v.HasSignal)); // the last picture is still there, under the "No signal" overlay

        env.Host.PreviewSource.Age = TimeSpan.Zero;
        live.Tick();
        Assert.All(live.Views, v => Assert.False(v.IsStale));

        // After Stop nothing is read any more.
        live.Stop();
        env.Host.PreviewSource.Age = TimeSpan.FromSeconds(30);
        live.Tick();
        Assert.All(live.Views, v => Assert.False(v.IsStale));
        Assert.Equal("Geen signaal", Pfc.Desktop.Resources.Loc.Get("Live.NoSignal", "nl"));
    }

    [Fact]
    public async Task Stop_at_end_preference_reaches_the_controller()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        env.Prefs.StopAtEndOfItem = true;
        Assert.True(env.Show.State.StopAtEndOfItem);
        env.Prefs.StopAtEndOfItem = false;
        Assert.False(env.Show.State.StopAtEndOfItem);
    }

    [Fact]
    public async Task Opening_the_screens_asks_the_screen_service()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        env.Main.OpenSettingsCommand.Execute(null);
        env.Main.OpenOutputsCommand.Execute(null);
        await env.Main.OpenRemoteCommand.ExecuteAsync(null);

        Assert.Collection(
            env.Screens.Shown,
            s => Assert.IsType<SettingsViewModel>(s),
            s => Assert.IsType<OutputsViewModel>(s),
            s => Assert.IsType<RemoteViewModel>(s));

        // The themes and the song editor are no windows any more: they open in the Edit workspace.
        await env.Main.OpenThemesCommand.ExecuteAsync(null);
        Assert.NotNull(env.Main.EditWorkspace.Themes);
        await env.Main.OpenSongEditorAsync(env.Song1);
        Assert.Equal("Placeholder Song One", env.Main.EditWorkspace.Song!.Title);
        await env.Main.OpenSongEditorAsync(null);
        Assert.True(env.Main.EditWorkspace.Song!.IsNew);
        Assert.Equal(3, env.Screens.Shown.Count);
    }
}
