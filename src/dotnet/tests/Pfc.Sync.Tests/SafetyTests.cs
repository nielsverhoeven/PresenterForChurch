// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Contracts;
using Pfc.Domain;
using Pfc.Storage;
using Pfc.Sync;
using static Pfc.Sync.Tests.TestDevice;

namespace Pfc.Sync.Tests;

/// <summary>What must not be lost, doubled or blocked when things go differently than usual.</summary>
public class SafetyTests
{
    private static Song Local(string title) => Song(title).ToSong();

    private static async Task<string> PictureAsync(TestDevice d, string name, string content)
    {
        string path = Path.Combine(d.Folder, name);
        await File.WriteAllBytesAsync(path, Bytes(content));
        return path;
    }

    [Fact]
    public async Task Identical_items_on_both_sides_are_matched_not_doubled()
    {
        var server = new FakeCentralServer();
        foreach (string title in (string[])["One", "Two", "Three"])
        {
            server.Put(ItemKinds.Song, title, Song(title));
        }

        Guid media = server.Put(ItemKinds.Media, "picture.png", Picture(), Bytes("same picture"));
        server.Put(ItemKinds.Theme, "Plain", Theme("Plain"));
        server.Put(ItemKinds.Theme, "Wall", Theme("Wall", media));
        await using TestDevice d = await CreateAsync(server, push: true);
        await d.Db.Songs.SaveManyAsync([Local("One"), Local("Two"), Local("Three")]);
        await d.Db.Themes.SaveAsync(Theme("Plain").Theme);
        await d.Db.Themes.SaveAsync(Theme("Wall").Theme with { BackgroundImagePath = await PictureAsync(d, "own.png", "same picture") });
        long[] ids = (await d.SongsAsync()).Select(s => s.Id).Order().ToArray();

        await d.SyncAsync();
        await d.SyncAsync();

        Assert.Equal(ids, (await d.SongsAsync()).Select(s => s.Id).Order());
        Assert.Equal(3, server.OfKind(ItemKinds.Song).Count());
        Assert.Equal(3, (await d.Db.Themes.ListAsync()).Count);
        Assert.Equal(2, server.OfKind(ItemKinds.Theme).Count());
        Assert.StartsWith(Path.Combine(d.Folder, "central-media"), (await d.ThemeAsync("Wall")).BackgroundImagePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_server_restored_from_a_backup_is_read_and_written_again()
    {
        var server = new FakeCentralServer();
        Guid id = server.Put(ItemKinds.Song, "Old", Song("Old"));
        await using TestDevice d = await CreateAsync(server, push: true);
        await d.SyncAsync();
        var backup = server.Backup();
        await d.Db.Songs.SaveAsync(Local("Made later"));
        await d.SyncAsync();

        server.Restore(backup);
        await d.SyncAsync();
        // A change after the restore gets a revision this computer saw before.
        server.Put(ItemKinds.Song, "Old, corrected", Song("Old, corrected"), id: id);
        await d.SyncAsync();

        Assert.Equal(["Made later", "Old, corrected"], (await d.SongsAsync()).Select(s => s.Title).Order());
        Assert.Equal(["Made later", "Old, corrected"], server.OfKind(ItemKinds.Song).Select(s => s.Name).Order());
    }

    [Fact]
    public async Task An_item_the_server_no_longer_knows_is_sent_as_new()
    {
        var server = new FakeCentralServer();
        await using TestDevice d = await CreateAsync(server, push: true);
        long id = await d.Db.Songs.SaveAsync(Local("Mine"));
        await d.SyncAsync();
        server.Forget(server.OfKind(ItemKinds.Song).Single().Id);
        await d.Db.Songs.SaveAsync((await d.Db.Songs.GetAsync(id))! with { Title = "Mine 2" });

        SyncReport refused = await d.SyncAsync();
        Assert.Single(refused.Skipped);
        await d.SyncAsync();

        Assert.Equal("Mine 2", server.OfKind(ItemKinds.Song).Single().Name);
    }

    [Fact]
    public async Task A_new_or_reset_server_gets_what_was_linked_to_the_old_one()
    {
        var server = new FakeCentralServer();
        await using TestDevice d = await CreateAsync(server, push: true);
        await d.Db.Songs.SaveAsync(Local("Mine"));
        await d.Db.Themes.SaveAsync(Theme("Wall").Theme with { BackgroundImagePath = await PictureAsync(d, "own.png", "a picture") });
        await d.SyncAsync();

        foreach (SyncItem item in server.Items.ToList())
        {
            server.Forget(item.Id);
        }

        server.Blobs.Clear();
        server.ServerId = Guid.NewGuid().ToString("D");
        await d.SyncAsync();

        Assert.Single(server.OfKind(ItemKinds.Song));
        Assert.Single(server.OfKind(ItemKinds.Theme));
        Assert.Single(server.OfKind(ItemKinds.Media));
    }

    [Fact]
    public async Task Replacing_one_of_two_media_items_with_the_same_bytes_moves_only_what_shows_it()
    {
        var server = new FakeCentralServer();
        Guid first = server.Put(ItemKinds.Media, "picture.png", Picture(), Bytes("shared"));
        Guid second = server.Put(ItemKinds.Media, "picture.png", Picture(), Bytes("shared"));
        server.Put(ItemKinds.Theme, "First", Theme("First", first));
        server.Put(ItemKinds.Theme, "Second", Theme("Second", second));
        server.Put(ItemKinds.Service, "S", Service("S", ServiceStatus.Ready,
            new ServiceEntry { Id = "a", Kind = ServiceEntryKind.Media, MediaId = first },
            new ServiceEntry { Id = "b", Kind = ServiceEntryKind.Media, MediaId = second }));
        await using TestDevice d = await CreateAsync(server, push: true);
        await d.SyncAsync();
        string shared = (await d.ThemeAsync("First")).BackgroundImagePath!;
        Assert.Equal(shared, (await d.ThemeAsync("Second")).BackgroundImagePath);

        server.Put(ItemKinds.Media, "picture.png", Picture(), Bytes("replaced"), first);
        server.Pushed.Clear();
        SyncReport report = await d.SyncAsync();
        await d.SyncAsync();

        string now = (await d.ThemeAsync("First")).BackgroundImagePath!;
        Assert.NotEqual(shared, now);
        Assert.Equal(shared, (await d.ThemeAsync("Second")).BackgroundImagePath);
        Assert.Equal([now, shared], (await d.ServicesAsync()).Single().Items.OfType<ImageItem>().Select(i => i.Path));
        Assert.Contains((await d.ServicesAsync()).Single().Id, report.ChangedServiceIds);
        Assert.Empty(server.Pushed);
        Assert.True(File.Exists(shared));
    }

    [Fact]
    public async Task Bibles_report_a_replaced_local_translation_and_keep_what_a_service_uses()
    {
        var server = new FakeCentralServer();
        Guid bible = server.Put(ItemKinds.Bible, "Test Bible", Bible(), Zefania());
        await using TestDevice d = await CreateAsync(server);
        await using (var own = new MemoryStream(Zefania("Own text")))
        {
            await d.Db.Bibles.ImportZefaniaAsync(own, "TEST");
        }

        SyncReport first = await d.SyncAsync();
        Assert.Contains(first.Skipped, i => i.Reason == "replaced the local translation TEST by the central one");

        await d.Db.Services.SaveAsync(new Service { Name = "Own", Items = [new BiblePassageItem("TEST", BibleReference.Parse("John 3:1"))] });
        server.Delete(bible);
        SyncReport deleted = await d.SyncAsync();

        Assert.Single(await d.Db.Bibles.ListAsync());
        Assert.Contains(deleted.Skipped, i => i.Kind == ItemKinds.Bible && i.Reason.Contains("used in service", StringComparison.Ordinal));
        Assert.Null(await d.Db.Sync.GetByCentralIdAsync(bible));
    }

    [Fact]
    public async Task A_song_deleted_here_comes_back_when_a_service_needs_it()
    {
        var server = new FakeCentralServer();
        Guid song = server.Put(ItemKinds.Song, "Needed", Song("Needed"));
        await using TestDevice d = await CreateAsync(server);
        await d.SyncAsync();
        await d.Db.Songs.DeleteAsync((await d.SongAsync("Needed")).Id);

        server.Put(ItemKinds.Service, "S", Service("S", ServiceStatus.Ready, SongEntry(song)));
        SyncReport report = await d.SyncAsync();

        Assert.Empty(report.Skipped);
        Assert.Equal((await d.SongAsync("Needed")).Id, Assert.IsType<SongItem>(Assert.Single((await d.ServicesAsync()).Single().Items)).SongId);
        Assert.Contains("song", server.KindCalls);
    }

    [Fact]
    public async Task What_stays_unresolved_is_reported_at_every_run_and_completed_when_it_arrives()
    {
        var server = new FakeCentralServer();
        Guid song = Guid.NewGuid();
        server.Put(ItemKinds.Service, "S", Service("S", ServiceStatus.Ready, SongEntry(song)));
        await using TestDevice d = await CreateAsync(server);

        Assert.Single((await d.SyncAsync()).Skipped);
        Assert.Single((await d.SyncAsync()).Skipped);
        server.Put(ItemKinds.Song, "Late", Song("Late"), id: song);
        Assert.Empty((await d.SyncAsync()).Skipped);
        Assert.Single((await d.ServicesAsync()).Single().Items);
    }

    [Fact]
    public async Task A_moved_library_folder_and_lost_files_are_repaired()
    {
        var server = new FakeCentralServer();
        Guid media = server.Put(ItemKinds.Media, "picture.png", Picture(), Bytes("a picture"));
        server.Put(ItemKinds.Theme, "Wall", Theme("Wall", media));
        server.Put(ItemKinds.Service, "S", Service("S", ServiceStatus.Ready, new ServiceEntry { Id = "a", Kind = ServiceEntryKind.Media, MediaId = media }));
        await using TestDevice d = await CreateAsync(server, push: true);
        await d.SyncAsync();
        string current = (await d.ThemeAsync("Wall")).BackgroundImagePath!;

        // As it looks after the folder was moved here from somewhere else, without central-media.
        string former = current.Replace(d.Folder, Path.Combine(d.Folder, "former"), StringComparison.Ordinal);
        Theme theme = await d.ThemeAsync("Wall");
        await d.Db.Themes.SaveAsync(theme with { BackgroundImagePath = former });
        Service service = (await d.ServicesAsync()).Single();
        await d.Db.Services.SaveAsync(service with { Items = [new ImageItem(former) { Id = "a", ThemeId = service.Items[0].ThemeId }] });
        SyncLink link = (await d.Db.Sync.ListAsync(ItemKinds.Service)).Single();
        await d.Db.Sync.UpsertAsync(link with { ContentHash = await HashOfServiceAsync(d) });
        File.Delete(current);
        server.Pushed.Clear();

        SyncReport report = await d.SyncAsync();

        Assert.True(File.Exists(current));
        Assert.Equal(current, (await d.ThemeAsync("Wall")).BackgroundImagePath);
        Assert.Equal(current, (await d.ServicesAsync()).Single().Items.OfType<ImageItem>().Single().Path);
        Assert.Contains(service.Id, report.ChangedServiceIds);
        Assert.Empty(server.Pushed);
        // It does not count as a local change.
        server.Put(ItemKinds.Service, "S2", Service("S2", ServiceStatus.Ready), id: server.OfKind(ItemKinds.Service).Single().Id);
        Assert.Empty((await d.SyncAsync()).Conflicts);
    }

    // The link of the service as it would be after a sync into the former folder.
    private static async Task<string> HashOfServiceAsync(TestDevice d)
    {
        Service stored = (await d.ServicesAsync()).Single();
        return CentralJson.ContentHash(ItemKinds.Service, new { stored.Name, stored.Date, Items = stored.Items.Cast<object>().ToArray() });
    }

    [Fact]
    public async Task A_lost_answer_followed_by_another_edit_is_no_conflict()
    {
        var server = new FakeCentralServer();
        Guid id = server.Put(ItemKinds.Song, "Shared", Song("Shared"));
        await using TestDevice d = await CreateAsync(server, push: true);
        await d.SyncAsync();
        await d.Db.Songs.SaveAsync((await d.SongAsync("Shared")) with { Title = "Edit one" });
        server.LosePushAnswer = true;
        await d.Engine.SyncAsync();
        await d.Db.Songs.SaveAsync((await d.SongAsync("Edit one")) with { Title = "Edit two" });

        SyncReport report = await d.SyncAsync();

        Assert.Empty(report.Conflicts);
        Assert.Equal("Edit two", Assert.Single(await d.SongsAsync()).Title);
        Assert.Equal("Edit two", server.Get(id).Name);
    }

    [Fact]
    public async Task What_could_not_be_read_is_read_again_by_another_version()
    {
        var server = new FakeCentralServer();
        server.Put("poster", "Unknown kind", new { x = 1 });
        server.Put(ItemKinds.Song, "Broken", new { title = 7 });
        await using TestDevice d = await CreateAsync(server);
        Assert.Equal(2, (await d.SyncAsync()).Skipped.Count);
        Assert.Empty((await d.SyncAsync()).Skipped);

        var newer = new SyncEngine(d.Db, (_, _) => server, appVersion: "99.0.0");
        SyncReport report = await newer.SyncAsync();

        Assert.Equal(2, report.Skipped.Count);
        Assert.Empty((await newer.SyncAsync()).Skipped);
    }

    [Fact]
    public async Task A_malformed_answer_is_an_error_in_the_stored_report()
    {
        var server = new FakeCentralServer { NoItems = true };
        await using TestDevice d = await CreateAsync(server);

        SyncReport report = await d.Engine.SyncAsync();

        Assert.False(report.Completed);
        Assert.Single(report.Errors);
        Assert.Single((await d.Engine.GetSettingsAsync()).LastReport!.Errors);
    }

    [Fact]
    public async Task An_item_the_disk_fails_on_is_set_aside_after_three_runs()
    {
        var server = new FakeCentralServer { PageSize = 1 };
        Guid media = server.Put(ItemKinds.Media, "picture.png", Picture(), Bytes("a picture"));
        server.Put(ItemKinds.Song, "Behind it", Song("Behind it"));
        server.BrokenBlob = server.Get(media).Blob!.Hash;
        await using TestDevice d = await CreateAsync(server);

        for (int run = 1; run <= 2; run++)
        {
            Assert.False((await d.Engine.SyncAsync()).Completed);
            Assert.Empty(await d.SongsAsync());
        }

        SyncReport third = await d.Engine.SyncAsync();
        Assert.True(third.Completed);
        Assert.Single(third.Errors);
        Assert.Single(await d.SongsAsync());
        Assert.Single((await d.Engine.SyncAsync()).Errors);

        server.BrokenBlob = null;
        await d.SyncAsync();
        Assert.Single(await d.Db.Sync.ListAsync(ItemKinds.Media));
    }

    [Fact]
    public async Task A_changed_service_that_went_back_to_draft_is_reported()
    {
        var server = new FakeCentralServer();
        Guid id = server.Put(ItemKinds.Service, "S", Service("S", ServiceStatus.Ready));
        await using TestDevice d = await CreateAsync(server);
        await d.SyncAsync();
        await d.Db.Services.SaveAsync((await d.ServicesAsync()).Single() with { Name = "Changed here" });

        server.Put(ItemKinds.Service, "S", Service("S", ServiceStatus.Draft), id: id);
        SyncReport report = await d.SyncAsync();

        Assert.Equal("Changed here", Assert.Single(report.Skipped).Name);
    }

    [Fact]
    public async Task Connecting_switches_sending_off()
    {
        var server = new FakeCentralServer();
        await using TestDevice d = await CreateAsync(server, push: true);

        await d.Engine.ConnectAsync("https://other.example.org", "good-code", "Test computer");

        Assert.False((await d.Engine.GetSettingsAsync()).PushChanges);
    }

    [Fact]
    public async Task A_file_the_logo_setting_shows_is_not_removed()
    {
        var server = new FakeCentralServer();
        Guid media = server.Put(ItemKinds.Media, "picture.png", Picture(), Bytes("a logo"));
        await using TestDevice d = await CreateAsync(server);
        await d.SyncAsync();
        string file = Directory.GetFiles(Path.Combine(d.Folder, "central-media"), "*.png", SearchOption.AllDirectories).Single();
        await d.Db.Settings.SetAsync("outputs.logo_path", file);

        server.Delete(media);
        await d.SyncAsync();
        await d.SyncAsync();
        Assert.True(File.Exists(file));

        await d.Db.Settings.DeleteAsync("outputs.logo_path");
        await d.SyncAsync();
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task Leftovers_of_interrupted_transfers_are_removed()
    {
        var server = new FakeCentralServer();
        await using TestDevice d = await CreateAsync(server);
        string folder = Directory.CreateDirectory(Path.Combine(d.Folder, "central-media", "ab")).FullName;
        string part = Path.Combine(folder, "file.png.0123.part");
        string bible = Path.Combine(d.Folder, "central-media", "bible-0123.tmp");
        await File.WriteAllTextAsync(part, "x");
        await File.WriteAllTextAsync(bible, "x");

        await d.SyncAsync();

        Assert.False(File.Exists(part));
        Assert.False(File.Exists(bible));
    }

    [Fact]
    public async Task An_edit_of_an_item_that_changed_underneath_becomes_a_local_copy()
    {
        var server = new FakeCentralServer();
        Guid song = server.Put(ItemKinds.Song, "Song", Song("Song"));
        Guid theme = server.Put(ItemKinds.Theme, "Look", Theme("Look"));
        await using TestDevice d = await CreateAsync(server, push: true);
        await d.SyncAsync();
        Song loadedSong = await d.SongAsync("Song");
        Theme loadedTheme = await d.ThemeAsync("Look");
        server.Put(ItemKinds.Song, "Song", Song("Song", "newer line"), id: song);
        server.Put(ItemKinds.Theme, "Look", Theme("Look", color: "#222222"), id: theme);
        await d.SyncAsync();

        LocalSave savedSong = await LocalEdits.SaveSongAsync(d.Db, loadedSong, loadedSong with { Language = "en" });
        LocalSave savedTheme = await LocalEdits.SaveThemeAsync(d.Db, loadedTheme, loadedTheme with { BackgroundColor = "#333333" });
        server.Pushed.Clear();
        await d.SyncAsync();

        Assert.Equal((true, "Song (local copy)"), (savedSong.SavedAsCopy, savedSong.Name));
        Assert.Equal((true, "Look (local copy)"), (savedTheme.SavedAsCopy, savedTheme.Name));
        Assert.Equal("newer line", (await d.SongAsync("Song")).Sections[0].Lines[0]);
        Assert.Equal("#222222", (await d.ThemeAsync("Look")).BackgroundColor);
        Assert.Empty(server.Pushed);
        Song again = await d.SongAsync("Song");
        Assert.False((await LocalEdits.SaveSongAsync(d.Db, again, again with { Language = "en" })).SavedAsCopy);
    }
}
