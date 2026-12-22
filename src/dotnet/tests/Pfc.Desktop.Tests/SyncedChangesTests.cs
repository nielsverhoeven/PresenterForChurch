// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Domain;
using Pfc.Sync;

namespace Pfc.Desktop.Tests;

/// <summary>A sync changes the library while the operator has something open.</summary>
public class SyncedChangesTests
{
    private static TextSlidesItem Text(string title) => new(title, ["placeholder"]);

    private static async Task<Service> OpenAsync(TestEnv env)
    {
        Service open = env.Main.Workspace.Current!;
        return (await env.Db.Services.GetAsync(open.Id))!;
    }

    [Fact]
    public async Task A_service_rewritten_by_a_sync_is_read_again_without_touching_what_is_live()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await env.Main.Workspace.AddItemAsync(Text("Shown"));
        Service stored = await OpenAsync(env);
        env.Main.NextCommand.Execute(null);
        var live = env.Show.State.Live;
        Assert.NotNull(live);
        await env.Db.Services.SaveAsync(stored with { Name = "From the server", Items = [.. stored.Items, Text("Added there")] });

        env.Host.SyncHost.RaiseLoadedServiceChanged(stored.Id);
        await env.WaitForUiAsync(() => env.Main.Workspace.Current!.Name == "From the server"
            && env.Show.State.Service!.Items.Count == stored.Items.Count + 1);

        Assert.Equal((live.ItemId, live.Index), (env.Show.State.Live!.ItemId, env.Show.State.Live.Index));
        await env.Main.Workspace.AddItemAsync(Text("Mine"));
        Assert.Equal(stored.Id, env.Main.Workspace.Current!.Id);
        Assert.Contains((await OpenAsync(env)).Items, i => i is TextSlidesItem { Title: "Added there" });
    }

    [Fact]
    public async Task A_song_changed_by_a_sync_shows_in_the_open_service_without_touching_what_is_live()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await env.Main.Workspace.AddItemAsync(new SongItem(env.Song1));
        string item = env.Main.Workspace.Current!.Items[^1].Id;
        env.Show.Execute(new Pfc.Show.ItemGoto(item), Pfc.Show.CommandOrigin.Operator);
        string shown = env.Show.State.Live!.Text;
        Song song = (await env.Db.Songs.GetAsync(env.Song1))!;
        await env.Db.Songs.SaveAsync(song with { Sections = [.. song.Sections.Select(s => s with { Lines = ["Text from the server"] })] });

        env.Host.SyncHost.RaiseLibraryChanged();

        await env.WaitForUiAsync(() =>
        {
            Assert.Equal(shown, env.Show.State.Live!.Text);
            return env.Main.Grid.Tiles.Count > 0 && env.Main.Grid.Tiles[0].Text == "Text from the server";
        });
    }

    [Fact]
    public async Task An_edit_never_overwrites_a_service_that_changed_underneath()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        Service stored = await OpenAsync(env);
        await env.Db.Services.SaveAsync(stored with { Name = "From the server" });

        await env.Main.Workspace.AddItemAsync(Text("Mine"));

        Service copy = env.Main.Workspace.Current!;
        Assert.NotEqual(stored.Id, copy.Id);
        Assert.Equal(stored.Name + " (local copy)", copy.Name);
        Assert.Contains(copy.Items, i => i is TextSlidesItem { Title: "Mine" });
        Assert.Equal("From the server", (await env.Db.Services.GetAsync(stored.Id))!.Name);
        Assert.Equal(Loc.Format("Notice.SavedAsCopy", copy.Name), env.Main.ErrorMessage);
        await env.Main.Workspace.AddItemAsync(Text("More"));
        Assert.Equal(copy.Id, env.Main.Workspace.Current!.Id);
    }

    [Fact]
    public async Task An_edit_of_a_removed_service_is_saved_as_a_new_one()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        Service stored = await OpenAsync(env);
        await env.Db.Services.DeleteAsync(stored.Id);

        env.Host.SyncHost.RaiseLoadedServiceChanged(stored.Id);
        await env.Main.Workspace.AddItemAsync(Text("Mine"));

        Assert.Equal(stored.Name + " (local copy)", (await OpenAsync(env)).Name);
    }

    [Fact]
    public async Task The_song_editor_does_not_overwrite_a_newer_text()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        Song loaded = (await env.Db.Songs.GetAsync(env.Song1))!;
        var vm = new SongEditorViewModel(env.Db, loaded, new ImmediateUiDispatcher(), _ => { });
        string? copied = null;
        vm.SavedAsCopy += name => copied = name;
        await env.Db.Songs.SaveAsync(loaded with { Title = "Newer title" });

        vm.Language = "en";
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(loaded.Title + " (local copy)", copied);
        Assert.Equal("Newer title", (await env.Db.Songs.GetAsync(env.Song1))!.Title);
        Assert.Contains(await env.Db.Songs.GetAllAsync(), s => s.Title == copied);
    }

    [Fact]
    public async Task The_theme_screen_does_not_overwrite_a_newer_theme()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        var vm = new ThemesViewModel(env.Db, new ImmediateUiDispatcher(), _ => { });
        string? copied = null;
        vm.SavedAsCopy += name => copied = name;
        await vm.LoadAsync();
        await env.WaitForUiAsync(() => vm.Name == "Default" && vm.PreviewTheme.Id != 0);
        Theme stored = await env.Db.Themes.GetDefaultAsync();
        await env.Db.Themes.SaveAsync(stored with { BackgroundColor = "#222222" });

        vm.TextColor = "#EEEEEE";
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Default (local copy)", copied);
        Assert.Equal("#222222", (await env.Db.Themes.GetAsync(stored.Id))!.BackgroundColor);
    }

    [Fact]
    public void The_last_result_names_the_copies_and_what_was_left_out()
    {
        Loc.SetLanguage("en");
        SyncSummary summary = AppSyncHost.Summary(new SyncReport
        {
            Conflicts = [new SyncConflict("song", "Mine", "Mine (local copy)", "x")],
            Skipped = [.. Enumerable.Range(1, 30).Select(i => new SyncIssue("song", "Item " + i, "left out"))],
        });

        Assert.Equal(20, summary.Details!.Count);
        Assert.Contains("Mine (local copy)", summary.Details[0], StringComparison.Ordinal);
        Assert.Equal("Item 1: left out", summary.Details[1]);
        Assert.Contains("12", summary.Details[^1], StringComparison.Ordinal);
    }
}
