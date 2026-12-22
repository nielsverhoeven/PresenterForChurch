// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Domain;
using Pfc.Show;

namespace Pfc.Desktop.Tests;

/// <summary>The source panel without a window: sources, contents, filter, moving, removing and undo (work package UX2).</summary>
public class SourcesTests
{
    private static SourceRowViewModel Source(TestEnv env, SourceKind kind) => env.Main.Library.Sources.First(s => s.Kind == kind);

    private static async Task<string> GoLiveAsync(TestEnv env, string itemId, int slide = 1)
    {
        env.Show.Execute(new SlideGoto(itemId, slide), CommandOrigin.Operator);
        await TestEnv.WaitForAsync(() => env.Show.State.Live is not null);
        return env.Show.State.Live!.Text;
    }

    [Fact]
    public async Task The_sources_are_the_services_newest_first_and_the_library_with_a_row_per_songbook()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await env.Db.Services.SaveAsync(new Service { Name = "Last year", Date = new DateOnly(2025, 12, 28) });
        await env.Db.Services.SaveAsync(new Service { Name = "Far ahead", Date = new DateOnly(2099, 1, 1), Items = [new TextSlidesItem("Welcome", ["Welcome"])] });
        await env.Main.ServicePanel.RefreshServicesAsync();
        SourcesViewModel sources = env.Main.Sources;

        Assert.Equal(["Far ahead", "Sunday service", "Last year"], env.Main.ServicePanel.ServiceRows.Select(r => r.Title));
        Assert.Equal(["1", "0", "0"], env.Main.ServicePanel.ServiceRows.Select(r => r.CountText));
        Assert.Equal([false, true, false], env.Main.ServicePanel.ServiceRows.Select(r => r.IsOpen));
        Assert.Contains("2099", env.Main.ServicePanel.ServiceRows[0].Detail, StringComparison.Ordinal);

        Assert.Equal(
            [SourceKind.AllSongs, SourceKind.Songbook, SourceKind.Songbook, SourceKind.Texts, SourceKind.Pictures],
            env.Main.Library.Sources.Select(s => s.Kind));
        Assert.Equal(["All songs", "Hymn", "Placeholder", "Texts", "Pictures"], env.Main.Library.Sources.Select(s => s.Title));
        Assert.Equal(["3", "1", "1", "", ""], env.Main.Library.Sources.Select(s => s.CountText));

        // The open service is the chosen source at the start; its items are the contents.
        Assert.Same(env.Main.ServicePanel.ServiceRows[1], sources.Selected);
        Assert.True(sources.IsServiceChosen);
        Assert.Equal("SUNDAY SERVICE", sources.ContentsTitle);
        Assert.Equal("0", sources.ContentsCount);
        Assert.True(sources.IsServiceEmpty);
    }

    [Fact]
    public async Task A_new_songbook_gets_a_row_and_an_empty_one_loses_it()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        long id = await env.Db.Songs.SaveAsync(TestEnv.MakeSong("Sample Song Four", "An invented line", "Blue Book", 7));
        await env.Main.Library.SearchNowAsync(string.Empty);
        Assert.Equal(["All songs", "Blue Book", "Hymn", "Placeholder", "Texts", "Pictures", "Bible"], env.Main.Library.Sources.Select(s => s.Title));
        Assert.Equal("4", env.Main.Library.Sources[0].CountText);

        await env.Db.Songs.DeleteAsync(id);
        await env.Main.Library.SearchNowAsync(string.Empty);
        Assert.Equal(["All songs", "Hymn", "Placeholder", "Texts", "Pictures", "Bible"], env.Main.Library.Sources.Select(s => s.Title));
    }

    [Fact]
    public async Task Songs_show_number_and_title_and_a_songbook_is_in_the_order_of_its_numbers()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await env.Db.Songs.SaveAsync(TestEnv.MakeSong("Zebra Song", "An invented line", "Hymn", 2));
        await env.Db.Songs.SaveAsync(TestEnv.MakeSong("Apple Song", "An invented line", "Hymn", 100));
        await env.Main.Library.SearchNowAsync(string.Empty);
        SourcesViewModel sources = env.Main.Sources;

        sources.Choose(Source(env, SourceKind.AllSongs));
        await TestEnv.WaitForAsync(() => env.Main.Library.Songs.Count == 5);
        Assert.True(sources.IsSongsChosen);
        Assert.Equal("ALL SONGS", sources.ContentsTitle);
        Assert.Equal("5", sources.ContentsCount);
        Assert.Equal(["Apple Song", "Placeholder Song One", "Placeholder Song Two", "Sample Hymn Three", "Zebra Song"], env.Main.Library.Songs.Select(s => s.Title));
        Assert.Equal(["Hymn 100", "Placeholder 12", "", "Hymn 413", "Hymn 2"], env.Main.Library.Songs.Select(s => s.Detail));
        Assert.All(env.Main.Library.Songs, s => Assert.Equal(string.Empty, s.Number));

        sources.Choose(env.Main.Library.Sources.First(s => s.Title == "Hymn"));
        await TestEnv.WaitForAsync(() => env.Main.Library.Songs.Count == 3);
        Assert.Equal("HYMN", sources.ContentsTitle);
        Assert.Equal(["2", "100", "413"], env.Main.Library.Songs.Select(s => s.Number));
        Assert.Equal(["Zebra Song", "Apple Song", "Sample Hymn Three"], env.Main.Library.Songs.Select(s => s.Title));
        Assert.All(env.Main.Library.Songs, s => Assert.Equal(string.Empty, s.Detail));

        // The filter of a songbook stays inside that songbook.
        sources.FilterText = "song";
        await TestEnv.WaitForAsync(() => env.Main.Library.Songs.Count == 2);
        Assert.Equal(["Apple Song", "Zebra Song"], env.Main.Library.Songs.Select(s => s.Title).Order());
        Assert.Equal("2", sources.ContentsCount);
        sources.FilterText = "413";
        await TestEnv.WaitForAsync(() => env.Main.Library.Songs is [{ Title: "Sample Hymn Three" }]);
    }

    [Fact]
    public async Task Choosing_a_source_never_changes_what_is_live()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        long other = await env.Db.Services.SaveAsync(new Service { Name = "Another", Date = new DateOnly(2020, 1, 1), Items = [new TextSlidesItem("Welcome", ["Welcome"])] });
        await env.Main.ServicePanel.RefreshServicesAsync();
        string liveText = await GoLiveAsync(env, song);
        SlideRef live = env.Show.State.Live!;
        SourcesViewModel sources = env.Main.Sources;

        foreach (SourceRowViewModel source in env.Main.Library.Sources.ToArray())
        {
            sources.Choose(source);
            Assert.Same(source, sources.Selected);
            Assert.Equal(live, env.Show.State.Live);
        }

        sources.FilterText = "hymn";
        await TestEnv.WaitForAsync(() => env.Main.Library.Songs.Count == 1);
        Assert.Equal(live, env.Show.State.Live);

        // Another service: it is opened, the grid follows, the live slide stays.
        sources.Choose(env.Main.ServicePanel.ServiceRows.First(r => r.ServiceId == other));
        await TestEnv.WaitForAsync(() => env.Show.State.Service!.ServiceId == other);
        Assert.Equal("ANOTHER", sources.ContentsTitle);
        Assert.Equal("1", sources.ContentsCount);
        Assert.Equal(liveText, env.Show.State.Live!.Text);
        Assert.False(env.Show.State.Blank);
    }

    [Fact]
    public async Task Search_covers_the_whole_library_whatever_source_is_chosen()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        SourcesViewModel sources = env.Main.Sources;
        var asked = new List<SourceFocus>();
        sources.FocusRequested += asked.Add;

        sources.Choose(env.Main.Library.Sources.First(s => s.Title == "Hymn"));
        await TestEnv.WaitForAsync(() => env.Main.Library.Songs.Count == 1);
        env.Main.Handle(new KeyAction(KeyCommand.FocusSearch));
        Assert.Equal(SourceKind.AllSongs, sources.Selected!.Kind);
        Assert.Equal([SourceFocus.Filter], asked);
        await TestEnv.WaitForAsync(() => env.Main.Library.Songs.Count == 3);
        sources.FilterText = "placeholder";
        await TestEnv.WaitForAsync(() => env.Main.Library.Songs.Count == 2);

        // From the open service, and from an "add" action.
        sources.ShowOpenServiceCommand.Execute(null);
        Assert.True(sources.IsServiceChosen);
        env.Main.Handle(new KeyAction(KeyCommand.FocusSearch));
        Assert.Equal(SourceKind.AllSongs, sources.Selected!.Kind);
        Assert.Equal(string.Empty, sources.FilterText);
        await TestEnv.WaitForAsync(() => env.Main.Library.Songs.Count == 3);

        sources.ShowTextsCommand.Execute(null);
        Assert.True(sources.IsTextsChosen);
        sources.FilterText = "hymn";
        Assert.Equal(SourceKind.AllSongs, sources.Selected!.Kind);
        await TestEnv.WaitForAsync(() => env.Main.Library.Songs is [{ Title: "Sample Hymn Three" }]);
    }

    [Fact]
    public async Task The_filter_of_a_service_hides_rows_and_the_count_says_how_many_are_left()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await env.BuildServiceAsync();
        SourcesViewModel sources = env.Main.Sources;
        Assert.Equal("3", sources.ContentsCount);

        sources.FilterText = "WELC";
        Assert.Equal([false, false, true], env.Main.ServicePanel.Items.Select(r => r.MatchesFilter));
        Assert.Equal("1 of 3", sources.ContentsCount);
        Assert.Equal(3, env.Show.State.Service!.Items.Count);

        // Leaving the source clears its filter.
        sources.Choose(Source(env, SourceKind.Texts));
        sources.ShowOpenServiceCommand.Execute(null);
        Assert.Equal(string.Empty, sources.FilterText);
        Assert.All(env.Main.ServicePanel.Items, r => Assert.True(r.MatchesFilter));
    }

    [Fact]
    public async Task Several_songs_are_added_at_once_in_the_order_of_the_list()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        LibraryViewModel library = env.Main.Library;
        library.SelectedSong = library.Songs[2];
        library.SelectedSongs = [library.Songs[0], library.Songs[2]];
        await library.AddSongCommand.ExecuteAsync(null);
        Assert.Equal(["Placeholder Song One", "Sample Hymn Three"], env.Show.State.Service!.Items.Select(i => i.Title));
        Assert.Equal("2", env.Main.ServicePanel.ServiceRows.Single().CountText);

        // A selection made from code wins from an older selection of the list.
        library.SelectedSong = library.Songs[1];
        await library.AddSongCommand.ExecuteAsync(null);
        Assert.Equal("Placeholder Song Two", env.Show.State.Service!.Items[^1].Title);
        Assert.Equal(env.Show.State.Service.Items[^1].ItemId, env.Show.State.SelectedItemId);
    }

    [Fact]
    public async Task Songs_dropped_on_another_service_are_added_there_without_opening_it()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        long other = await env.Db.Services.SaveAsync(new Service { Name = "Another", Date = new DateOnly(2020, 1, 1) });
        await env.Main.ServicePanel.RefreshServicesAsync();
        string liveText = await GoLiveAsync(env, song);
        ServiceOutline open = env.Show.State.Service!;

        await env.Main.Library.AddSongsAsync([env.Main.Library.Songs[0], env.Main.Library.Songs[1]], other);

        Assert.Equal(2, (await env.Db.Services.GetAsync(other))!.Items.Count);
        Assert.Same(open, env.Show.State.Service);
        Assert.Equal(liveText, env.Show.State.Live!.Text);
        await TestEnv.WaitForAsync(() => env.Main.ServicePanel.ServiceRows.First(r => r.ServiceId == other).CountText == "2");
    }

    [Fact]
    public async Task Reordering_during_a_live_slide_leaves_the_live_slide_alone()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, string passage, string text) = await env.BuildServiceAsync();
        await GoLiveAsync(env, song, 2);
        SlideRef live = env.Show.State.Live!;
        ServicePanelViewModel panel = env.Main.ServicePanel;

        // With the keys and buttons: one place down, then up again.
        panel.SelectedRow = panel.Items.First(r => r.ItemId == song);
        await panel.MoveDownCommand.ExecuteAsync(null);
        Assert.Equal([passage, song, text], env.Show.State.Service!.Items.Select(i => i.ItemId));
        Assert.Equal(live, env.Show.State.Live);
        await panel.MoveUpCommand.ExecuteAsync(null);
        Assert.Equal([song, passage, text], env.Show.State.Service!.Items.Select(i => i.ItemId));
        Assert.Equal(live, env.Show.State.Live);

        // By dragging: the live item to the end, then two rows together to the front.
        await panel.MoveRowsToAsync([panel.Items[0]], 3);
        Assert.Equal([passage, text, song], env.Show.State.Service!.Items.Select(i => i.ItemId));
        Assert.Equal(live, env.Show.State.Live);
        Assert.True(panel.Items[2].IsLive);
        Assert.Equal([1, 2, 3], panel.Items.Select(r => r.Number));

        await panel.MoveRowsToAsync([panel.Items[1], panel.Items[2]], 0);
        Assert.Equal([text, song, passage], env.Show.State.Service!.Items.Select(i => i.ItemId));
        Assert.Equal(live, env.Show.State.Live);
        Assert.Equal([text, song, passage], (await env.Db.Services.GetAsync(env.Main.Workspace.Current!.Id))!.Items.Select(i => i.Id));

        // Paging goes on in the live item.
        env.Main.Handle(new KeyAction(KeyCommand.Next));
        Assert.Equal(song, env.Show.State.Live!.ItemId);
        Assert.Equal(live.Index + 1, env.Show.State.Live.Index);
    }

    [Fact]
    public async Task Several_selected_rows_move_together()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, string passage, string text) = await env.BuildServiceAsync();
        ServicePanelViewModel panel = env.Main.ServicePanel;
        panel.SelectedRow = panel.Items[1];
        panel.SelectedRows = [panel.Items[1], panel.Items[2]];
        await panel.MoveUpCommand.ExecuteAsync(null);
        Assert.Equal([passage, text, song], env.Show.State.Service!.Items.Select(i => i.ItemId));

        // At the edge nothing happens.
        await panel.MoveUpCommand.ExecuteAsync(null);
        Assert.Equal([passage, text, song], env.Show.State.Service!.Items.Select(i => i.ItemId));
        await panel.MoveDownCommand.ExecuteAsync(null);
        Assert.Equal([song, passage, text], env.Show.State.Service!.Items.Select(i => i.ItemId));
    }

    [Fact]
    public async Task Removing_asks_no_question_and_can_be_undone()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, string passage, string text) = await env.BuildServiceAsync();
        await GoLiveAsync(env, song);
        SlideRef live = env.Show.State.Live!;
        ServicePanelViewModel panel = env.Main.ServicePanel;
        Assert.Equal(TimeSpan.FromSeconds(10), panel.UndoDuration);
        Assert.False(panel.HasUndo);

        // One command removes; no second step. Also the live item: the slide stays on screen.
        panel.SelectedRow = panel.Items[0];
        panel.SelectedRows = [panel.Items[0], panel.Items[2]];
        await panel.RemoveSelectedCommand.ExecuteAsync(null);
        Assert.Equal([passage], env.Show.State.Service!.Items.Select(i => i.ItemId));
        Assert.Single((await env.Db.Services.GetAsync(env.Main.Workspace.Current!.Id))!.Items);
        Assert.Equal(live, env.Show.State.Live);
        Assert.True(panel.HasUndo);
        Assert.Equal("Removed 2 items", panel.UndoMessage);

        await panel.UndoCommand.ExecuteAsync(null);
        Assert.Equal([song, passage, text], env.Show.State.Service!.Items.Select(i => i.ItemId));
        Assert.Equal([song, passage, text], (await env.Db.Services.GetAsync(env.Main.Workspace.Current!.Id))!.Items.Select(i => i.Id));
        Assert.Equal(live, env.Show.State.Live);
        Assert.False(panel.HasUndo);

        // A second Undo has nothing to undo.
        await panel.UndoCommand.ExecuteAsync(null);
        Assert.Equal(3, env.Show.State.Service!.Items.Count);

        panel.SelectedRow = panel.Items[1];
        await panel.RemoveSelectedCommand.ExecuteAsync(null);
        Assert.StartsWith("Removed “John 3:16", panel.UndoMessage, StringComparison.Ordinal);
        panel.DismissUndoCommand.Execute(null);
        Assert.False(panel.HasUndo);
        Assert.Equal([song, text], env.Show.State.Service!.Items.Select(i => i.ItemId));
    }

    [Fact]
    public async Task The_undo_bar_goes_away_after_its_time_and_the_removal_stays()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, string passage, string text) = await env.BuildServiceAsync();
        ServicePanelViewModel panel = env.Main.ServicePanel;
        panel.UndoDuration = TimeSpan.FromMilliseconds(400);

        panel.SelectedRow = panel.Items[2];
        await panel.RemoveSelectedCommand.ExecuteAsync(null);
        Assert.True(panel.HasUndo);

        // A second removal starts the time again and replaces what Undo brings back.
        await Task.Delay(250);
        panel.SelectedRow = panel.Items[0];
        await panel.RemoveSelectedCommand.ExecuteAsync(null);
        await Task.Delay(250);
        Assert.True(panel.HasUndo);
        Assert.Equal("Removed “Placeholder Song One”", panel.UndoMessage);

        await TestEnv.WaitForAsync(() => !panel.HasUndo);
        await panel.UndoCommand.ExecuteAsync(null);
        Assert.Equal([passage], env.Show.State.Service!.Items.Select(i => i.ItemId));
        Assert.DoesNotContain(song, env.Show.State.Service.Items.Select(i => i.ItemId));
        Assert.DoesNotContain(text, env.Show.State.Service.Items.Select(i => i.ItemId));
    }

    [Fact]
    public async Task Undo_puts_items_back_in_their_own_service_also_when_another_is_open()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await env.BuildServiceAsync();
        ServicePanelViewModel panel = env.Main.ServicePanel;
        string removedTitle = panel.Items[0].Title;
        panel.SelectedRow = panel.Items[0];
        await panel.RemoveSelectedCommand.ExecuteAsync(null);
        long first = env.Main.Workspace.Current!.Id;

        panel.NameEdit = "Evening service";
        await panel.NewServiceCommand.ExecuteAsync(null);
        await panel.UndoCommand.ExecuteAsync(null);

        // Not into the service that is open now, and not lost either: back at the top of the service it came from.
        Assert.Empty(env.Show.State.Service!.Items);
        Service back = (await env.Db.Services.GetAsync(first))!;
        Assert.Equal(3, back.Items.Count);
        await panel.OpenAsync(first);
        await TestEnv.WaitForAsync(() => panel.Items.Count == 3);
        Assert.Equal(removedTitle, panel.Items[0].Title);
    }

    [Fact]
    public async Task Removals_shortly_after_each_other_are_undone_one_by_one()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await env.BuildServiceAsync();
        ServicePanelViewModel panel = env.Main.ServicePanel;
        string[] before = [.. panel.Items.Select(r => r.ItemId)];

        panel.SelectedRow = panel.Items[0];
        await panel.RemoveSelectedCommand.ExecuteAsync(null);
        await TestEnv.WaitForAsync(() => panel.Items.Count == 2);
        panel.SelectedRow = panel.Items[0];
        await panel.RemoveSelectedCommand.ExecuteAsync(null);
        await TestEnv.WaitForAsync(() => panel.Items.Count == 1 && panel.HasUndo);

        await panel.UndoCommand.ExecuteAsync(null);
        await TestEnv.WaitForAsync(() => panel.Items.Count == 2);
        Assert.True(panel.HasUndo, "The removal before it is offered next");
        await panel.UndoCommand.ExecuteAsync(null);
        await TestEnv.WaitForAsync(() => panel.Items.Count == 3 && !panel.HasUndo);
        Assert.Equal(before, panel.Items.Select(r => r.ItemId));
    }

    [Fact]
    public async Task Rows_that_the_filter_hides_are_not_removed_with_the_selection()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await env.BuildServiceAsync();
        ServicePanelViewModel panel = env.Main.ServicePanel;
        ServiceRowViewModel shown = panel.Items[0];
        panel.FilterText = shown.Title;
        Assert.Equal(1, panel.ShownCount);

        // Everything selected (as Ctrl+A does), with two of the three rows hidden.
        panel.SelectedRow = shown;
        panel.SelectedRows = [.. panel.Items];
        await panel.RemoveSelectedCommand.ExecuteAsync(null);
        await TestEnv.WaitForAsync(() => panel.Items.Count == 2);
        Assert.DoesNotContain(shown, panel.Items);
    }

    [Fact]
    public async Task A_deleted_service_comes_back_with_undo()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, string passage, string text) = await env.BuildServiceAsync();
        string liveText = await GoLiveAsync(env, song);
        ServicePanelViewModel panel = env.Main.ServicePanel;
        SourcesViewModel sources = env.Main.Sources;

        // The only service: deleting it leaves a new empty one, and undo removes that one again.
        long id = env.Main.Workspace.Current!.Id;
        await panel.DeleteServiceCommand.ExecuteAsync(null);
        Assert.Equal("Deleted service “Sunday service”", panel.UndoMessage);
        Assert.Empty(env.Show.State.Service!.Items);
        Assert.Single(await env.Db.Services.ListAsync());
        Assert.Equal(liveText, env.Show.State.Live!.Text);
        Assert.Same(panel.ServiceRows.Single(), sources.Selected);

        await panel.UndoCommand.ExecuteAsync(null);
        Assert.Equal([song, passage, text], env.Show.State.Service!.Items.Select(i => i.ItemId));
        Assert.Equal("Sunday service", (await env.Db.Services.ListAsync()).Single().Name);
        Assert.Equal(liveText, env.Show.State.Live!.Text);
        // It is the same service again: its own id (so the usage log does not count its songs twice), and "next" carries
        // on after the live slide instead of starting the service again.
        Assert.Equal(id, env.Main.Workspace.Current!.Id);
        Assert.Equal(id, env.Show.State.Service.ServiceId);
        Assert.Equal(song, env.Show.State.SelectedItemId);
        Assert.Equal((song, env.Show.State.Live.Index + 1), (env.Show.State.Next!.ItemId, env.Show.State.Next.Index));
        Assert.Equal("Sunday service", sources.Selected!.Title);
        Assert.True(sources.Selected.IsOpen);
        Assert.Equal("3", sources.ContentsCount);

        // A service that is not open: deleted from its row, the open one stays open.
        long other = await env.Db.Services.SaveAsync(new Service { Name = "Another", Date = new DateOnly(2020, 1, 1), Items = [new TextSlidesItem("Welcome", ["Welcome"])] });
        await panel.RefreshServicesAsync();
        ServiceOutline open = env.Show.State.Service!;
        await panel.DeleteServiceRowCommand.ExecuteAsync(panel.ServiceRows.First(r => r.ServiceId == other));
        Assert.Single(await env.Db.Services.ListAsync());
        Assert.Same(open, env.Show.State.Service);
        await panel.UndoCommand.ExecuteAsync(null);
        Assert.Equal(["Sunday service", "Another"], panel.ServiceRows.Select(r => r.Title));
        Assert.Equal(other, panel.ServiceRows[1].ServiceId);
        Assert.Same(open, env.Show.State.Service);
        Assert.Single((await env.Db.Services.GetAsync((await env.Db.Services.ListAsync())[1].Id))!.Items);
    }

    [Fact]
    public async Task A_new_service_is_named_in_its_row_and_services_and_text_items_can_be_renamed()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, string text) = await env.BuildServiceAsync();
        ServicePanelViewModel panel = env.Main.ServicePanel;
        SourcesViewModel sources = env.Main.Sources;
        long first = env.Main.Workspace.Current!.Id;

        // Without a name given, the new service starts in rename.
        await panel.NewServiceCommand.ExecuteAsync(null);
        SourceRowViewModel fresh = panel.ServiceRows.Single(r => r.IsOpen);
        Assert.Same(fresh, sources.Selected);
        Assert.True(fresh.IsRenaming);
        Assert.Equal("New service", fresh.EditName);
        fresh.EditName = "  Evening service ";
        await panel.CommitRenameAsync(fresh);
        Assert.False(fresh.IsRenaming);
        Assert.Equal("Evening service", env.Show.State.Service!.Name);
        Assert.Equal("EVENING SERVICE", sources.ContentsTitle);

        // Another service than the open one, and cancelling.
        SourceRowViewModel old = panel.ServiceRows.Single(r => r.ServiceId == first);
        panel.BeginRenameServiceCommand.Execute(old);
        Assert.False(fresh.IsRenaming);
        old.EditName = "Morning service";
        await panel.CommitRenameAsync(old);
        Assert.Equal("Morning service", (await env.Db.Services.GetAsync(first))!.Name);
        Assert.Equal("Evening service", env.Show.State.Service!.Name);
        panel.BeginRenameServiceCommand.Execute(old);
        old.EditName = "Thrown away";
        ServicePanelViewModel.CancelRename(old);
        await panel.CommitRenameAsync(old);
        Assert.Equal("Morning service", (await env.Db.Services.GetAsync(first))!.Name);

        // The command of the menu renames the open service in its row.
        await panel.RenameServiceCommand.ExecuteAsync(null);
        Assert.True(fresh.IsRenaming);
        ServicePanelViewModel.CancelRename(fresh);

        // A text item has a title of its own; a song takes it from the song.
        await panel.OpenAsync(first);
        await TestEnv.WaitForAsync(() => panel.Items.Count == 3);
        panel.SelectedRow = panel.Items.First(r => r.ItemId == song);
        Assert.True(panel.SelectedIsSong);
        Assert.False(panel.CanRenameSelectedItem);
        panel.BeginRenameItemCommand.Execute(null);
        Assert.False(panel.SelectedRow.IsRenaming);
        ServiceRowViewModel row = panel.Items.First(r => r.ItemId == text);
        panel.SelectedRow = row;
        Assert.True(panel.CanRenameSelectedItem);
        panel.BeginRenameItemCommand.Execute(null);
        Assert.True(row.IsRenaming);
        row.EditTitle = "Welcome and notices";
        await panel.CommitRenameItemAsync(row);
        Assert.Equal("Welcome and notices", env.Show.State.Service!.Items[2].Title);
        Assert.Equal("Welcome and notices", panel.Items[2].Title);
    }

    [Fact]
    public async Task The_add_actions_of_a_service_lead_to_the_right_source()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        SourcesViewModel sources = env.Main.Sources;
        var asked = new List<SourceFocus>();
        sources.FocusRequested += asked.Add;
        env.Prefs.SourcePanelVisible = false;

        sources.ShowTextsCommand.Execute(null);
        Assert.True(sources.IsTextsChosen);
        Assert.True(env.Prefs.SourcePanelVisible);
        Assert.Equal(2, env.Main.Library.SelectedTab);
        sources.ShowPicturesCommand.Execute(null);
        Assert.True(sources.IsPicturesChosen);
        // A Bible passage is not a form in this panel: the action opens the Bible workspace, and the panel stays as it is.
        Assert.Equal(WorkspaceKind.Show, env.Main.CurrentWorkspace);
        sources.ShowBibleCommand.Execute(null);
        Assert.Equal(WorkspaceKind.Bible, env.Main.CurrentWorkspace);
        Assert.True(sources.IsPicturesChosen);
        env.Main.OpenWorkspaceCommand.Execute(WorkspaceKind.Show);
        sources.ShowSongsCommand.Execute(null);
        Assert.True(sources.IsSongsChosen);
        Assert.Equal([SourceFocus.Contents, SourceFocus.Contents, SourceFocus.Filter], asked);
        Assert.Equal(string.Empty, sources.ContentsCount.Replace("3", string.Empty, StringComparison.Ordinal));

        // Another area that asks for a kind of library source by its number gets it.
        env.Main.Library.SelectedTab = 3;
        Assert.True(sources.IsPicturesChosen);
        env.Main.Library.SelectedTab = 0;
        Assert.True(sources.IsSongsChosen);
    }

    /// <summary>Accept of UX2: a list of 10,000 songs filters within 50 ms.</summary>
    [Fact]
    public async Task Ten_thousand_songs_are_listed_and_filtered_within_50_ms()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        string[] words = ["morning", "light", "harbour", "river", "lantern", "market", "quiet", "hills", "open", "door", "evening", "bells", "street", "garden", "bridge", "winter"];
        var songs = new List<Song>(10_000);
        for (int i = 0; i < 10_000; i++)
        {
            string title = $"{words[i % 16]} {words[(i / 16) % 16]} {words[(i / 256) % 16]} {i}";
            songs.Add(TestEnv.MakeSong(title, $"invented line {words[(i * 7) % 16]} {i}", i % 3 == 0 ? null : i % 3 == 1 ? "Sample Songbook" : "Other Book", i % 3 == 0 ? null : i / 3));
        }

        await env.Db.Songs.SaveManyAsync(songs);
        LibraryViewModel library = env.Main.Library;
        await library.SearchNowAsync(string.Empty);
        Assert.Equal(10_000, library.Songs.Count);
        Assert.Equal("10000", library.SongCountText.Replace(",", string.Empty, StringComparison.Ordinal).Replace(".", string.Empty, StringComparison.Ordinal).Replace("\u00a0", string.Empty, StringComparison.Ordinal).Replace("\u202f", string.Empty, StringComparison.Ordinal));
        Assert.Equal(["10000", "3333", "3333"], env.Main.Library.Sources.Take(3).Select(s => new string([.. s.CountText.Where(char.IsDigit)])));

        // What a typist sends: one letter, a word, two words, a number, a songbook number. Each is timed from the keystroke to the list.
        foreach ((string text, int atLeast) in new[] { ("m", 500), ("morn", 500), ("morning li", 30), ("lantern river", 30), ("4711", 1), ("other 1234", 0), ("zzzz", 0) })
        {
            double best = double.MaxValue;
            for (int run = 0; run < 5; run++)
            {
                var watch = Stopwatch.StartNew();
                await library.SearchNowAsync(text);
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
            }

            Assert.True(library.Songs.Count >= atLeast, $"\"{text}\" found {library.Songs.Count}");
            Assert.True(library.Songs.Count <= LibraryViewModel.MaxSearchResults);
            Assert.True(best < 50, $"Filtering on \"{text}\" took {best:0.0} ms");
        }

        await library.SearchNowAsync("m");
        Assert.Equal("500+", library.SongCountText);

        // Typing goes straight to the search (no waiting for a pause), and the last keystroke wins.
        var typed = Stopwatch.StartNew();
        foreach (string text in new[] { "l", "la", "lan", "lant", "lantern q" })
        {
            library.SearchText = text;
        }

        await TestEnv.WaitForAsync(() => library.Songs.Count > 0 && library.Songs.Count < 500 && library.Songs.All(s => s.Title.Contains("lantern", StringComparison.Ordinal) || s.FirstLine?.Contains("lantern", StringComparison.Ordinal) == true));
        Assert.True(typed.ElapsedMilliseconds < 1000, $"Typing five letters took {typed.ElapsedMilliseconds} ms to show");

        // One songbook of a third of the library, in the order of its numbers.
        var listed = Stopwatch.StartNew();
        await library.ShowSongsAsync("Other Book");
        Assert.Equal(3333, library.Songs.Count);
        Assert.Equal("0", library.Songs[0].Number);
        Assert.Equal("3332", library.Songs[^1].Number);
        Assert.True(listed.ElapsedMilliseconds < 500, $"Listing a songbook took {listed.ElapsedMilliseconds} ms");
    }
}
