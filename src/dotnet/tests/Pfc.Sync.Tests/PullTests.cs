// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Contracts;
using Pfc.Domain;
using Pfc.Sync;
using static Pfc.Sync.Tests.TestDevice;

namespace Pfc.Sync.Tests;

public class PullTests
{
    private sealed record Library(Guid Song, Guid Theme, Guid Media, Guid Bible, Guid Service);

    private static Library Fill(FakeCentralServer server)
    {
        // The service and the theme come first by revision: references must still resolve.
        Guid songId = Guid.NewGuid();
        Guid mediaId = Guid.NewGuid();
        Guid themeId = Guid.NewGuid();
        Guid service = server.Put(ItemKinds.Service, "Morning", Service("Morning", ServiceStatus.Ready,
            SongEntry(songId) with { Arrangement = "Short", ThemeId = themeId },
            new ServiceEntry { Id = "r", Kind = ServiceEntryKind.Bible, TranslationId = "TEST", Reference = "John 3:1-2" },
            new ServiceEntry { Id = "t", Kind = ServiceEntryKind.Text, Title = "Welcome", Slides = ["Slide one"] },
            new ServiceEntry { Id = "m", Kind = ServiceEntryKind.Media, MediaId = mediaId, Title = "Picture" }));
        server.Put(ItemKinds.Theme, "Evening", Theme("Evening", mediaId), id: themeId);
        server.Put(ItemKinds.Song, "Invented Song", Song("Invented Song"), id: songId);
        server.Put(ItemKinds.Media, "picture.png", Picture(), Bytes("not really a picture"), mediaId);
        Guid bible = server.Put(ItemKinds.Bible, "Test Bible", Bible(), Zefania());
        return new Library(songId, themeId, mediaId, bible, service);
    }

    [Fact]
    public async Task The_preferred_language_of_the_church_comes_along()
    {
        var server = new FakeCentralServer { Language = "nl" };
        await using TestDevice d = await CreateAsync(server);
        await d.SyncAsync();
        Assert.Equal("nl", (await d.Engine.GetSettingsAsync()).PreferredLanguage);

        // A language that this version does not have, or a server without the setting, gives none.
        string?[] none = ["xx", null];
        foreach (string? unknown in none)
        {
            server.Language = "nl";
            await d.SyncAsync();
            server.Language = unknown;
            await d.SyncAsync();
            Assert.Null((await d.Engine.GetSettingsAsync()).PreferredLanguage);
        }

        server.Language = "de";
        await d.SyncAsync();
        await d.Engine.DisconnectAsync();
        Assert.Null(await d.Db.Settings.GetAsync(SyncSettingKeys.Language));
    }

    [Fact]
    public async Task First_sync_brings_every_kind_and_resolves_references()
    {
        var server = new FakeCentralServer { PageSize = 1 };
        Fill(server);
        await using TestDevice d = await CreateAsync(server);
        long defaultTheme = (await d.Db.Themes.GetDefaultAsync()).Id;

        SyncReport report = await d.SyncAsync();

        Assert.Equal(5, report.Pulled);
        Assert.Empty(report.Skipped);
        Assert.Equal(5, report.Cursor);
        Song song = await d.SongAsync("Invented Song");
        Theme theme = await d.ThemeAsync("Evening");
        Assert.StartsWith(Path.Combine(d.Folder, "central-media"), theme.BackgroundImagePath, StringComparison.Ordinal);
        Assert.EndsWith(".png", theme.BackgroundImagePath, StringComparison.Ordinal);
        Assert.True(File.Exists(theme.BackgroundImagePath));
        Assert.Equal(defaultTheme, (await d.Db.Themes.GetDefaultAsync()).Id);
        Assert.Equal(2, await d.Db.Bibles.CountVersesAsync("TEST"));

        Service service = Assert.Single(await d.ServicesAsync());
        Assert.Equal("Morning", service.Name);
        Assert.Equal(new DateOnly(2027, 1, 3), service.Date);
        var songItem = Assert.IsType<SongItem>(service.Items[0]);
        Assert.Equal((song.Id, "Short", (long?)theme.Id), (songItem.SongId, songItem.Arrangement, songItem.ThemeId));
        Assert.Equal("TEST", Assert.IsType<BiblePassageItem>(service.Items[1]).TranslationId);
        Assert.Null(service.Items[1].ThemeId);
        Assert.Equal("r", service.Items[1].Id);
        Assert.Equal(["Slide one"], Assert.IsType<TextSlidesItem>(service.Items[2]).Slides);
        Assert.Equal(theme.BackgroundImagePath, Assert.IsType<ImageItem>(service.Items[3]).Path);
        Assert.Contains(service.Id, report.ChangedServiceIds);

        SyncReport again = await d.SyncAsync();
        Assert.Equal((0, 0, 0), (again.Pulled, again.Updated, again.Deleted));
        SyncConnectionSettings settings = await d.Engine.GetSettingsAsync();
        Assert.True(settings.IsConnected);
        Assert.Equal(5, settings.LastReport!.Cursor);
    }

    [Fact]
    public async Task An_incremental_sync_updates_in_place_and_keeps_local_ids()
    {
        var server = new FakeCentralServer();
        Library lib = Fill(server);
        await using TestDevice d = await CreateAsync(server);
        await d.SyncAsync();
        long songId = (await d.SongAsync("Invented Song")).Id;
        long themeId = (await d.ThemeAsync("Evening")).Id;
        long serviceId = (await d.ServicesAsync()).Single().Id;

        server.Put(ItemKinds.Song, "Renamed Song", Song("Renamed Song", "new placeholder line"), id: lib.Song);
        server.Put(ItemKinds.Theme, "Evening", Theme("Evening", lib.Media, "#202020"), id: lib.Theme);
        server.Put(ItemKinds.Service, "Morning 2", Service("Morning 2", ServiceStatus.Ready, SongEntry(lib.Song)), id: lib.Service);
        server.Put(ItemKinds.Bible, "Test Bible", Bible(), Zefania("Other text"), lib.Bible);
        SyncReport report = await d.SyncAsync();

        Assert.Equal((0, 4, 0), (report.Pulled, report.Updated, report.Deleted));
        Assert.Empty(report.Conflicts);
        Assert.Equal(songId, (await d.SongAsync("Renamed Song")).Id);
        Assert.Single(await d.SongsAsync());
        Assert.Equal(themeId, (await d.ThemeAsync("Evening")).Id);
        Assert.Equal("#202020", (await d.ThemeAsync("Evening")).BackgroundColor);
        Service service = Assert.Single(await d.ServicesAsync());
        Assert.Equal((serviceId, "Morning 2", 1), (service.Id, service.Name, service.Items.Count));
        var passage = await d.Db.Bibles.GetPassageAsync("TEST", BibleReference.Parse("John 3:1"));
        Assert.Equal("Other text 1", passage!.Verses.Single().Text);
    }

    [Fact]
    public async Task A_replaced_picture_moves_themes_and_services_to_the_new_file()
    {
        var server = new FakeCentralServer();
        Library lib = Fill(server);
        await using TestDevice d = await CreateAsync(server);
        await d.SyncAsync();
        string old = (await d.ThemeAsync("Evening")).BackgroundImagePath!;

        server.Put(ItemKinds.Media, "picture.png", Picture(), Bytes("another picture"), lib.Media);
        await d.SyncAsync();

        string now = (await d.ThemeAsync("Evening")).BackgroundImagePath!;
        Assert.NotEqual(old, now);
        Assert.True(File.Exists(now));
        Assert.True(File.Exists(old)); // not during the run that made it obsolete
        Assert.Equal(now, (await d.ServicesAsync()).Single().Items.OfType<ImageItem>().Single().Path);
        await d.SyncAsync();
        Assert.False(File.Exists(old));
        // Neither counts as a local change.
        server.Put(ItemKinds.Theme, "Evening", Theme("Evening", lib.Media, "#303030"), id: lib.Theme);
        server.Put(ItemKinds.Service, "Morning 3", Service("Morning 3", ServiceStatus.Ready, SongEntry(lib.Song)), id: lib.Service);
        Assert.Empty((await d.SyncAsync()).Conflicts);
    }

    [Fact]
    public async Task Deletions_remove_local_items()
    {
        var server = new FakeCentralServer();
        Library lib = Fill(server);
        await using TestDevice d = await CreateAsync(server);
        await d.SyncAsync();
        string picture = (await d.ThemeAsync("Evening")).BackgroundImagePath!;

        foreach (Guid id in (Guid[])[lib.Media, lib.Bible, lib.Theme, lib.Song, lib.Service])
        {
            server.Delete(id);
        }

        SyncReport report = await d.SyncAsync();

        Assert.Equal(5, report.Deleted);
        Assert.Empty(report.Skipped);
        Assert.Empty(await d.SongsAsync());
        Assert.Empty(await d.ServicesAsync());
        Assert.Single(await d.Db.Themes.ListAsync());
        Assert.Empty(await d.Db.Bibles.ListAsync());
        Assert.True(File.Exists(picture));
        await d.SyncAsync();
        Assert.False(File.Exists(picture));
    }

    [Fact]
    public async Task What_a_local_service_uses_is_kept_and_reported()
    {
        var server = new FakeCentralServer();
        Library lib = Fill(server);
        await using TestDevice d = await CreateAsync(server, push: true);
        await d.Engine.SetPushAsync(false);
        await d.SyncAsync();
        Song song = await d.SongAsync("Invented Song");
        Theme theme = await d.ThemeAsync("Evening");
        await d.Db.Services.SaveAsync(new Service { Name = "Own service", Items = [new SongItem(song.Id) { ThemeId = theme.Id }] });

        server.Delete(lib.Song);
        server.Delete(lib.Theme);
        server.Delete(lib.Media);
        SyncReport report = await d.SyncAsync();

        Assert.NotNull(await d.Db.Songs.GetAsync(song.Id));
        Assert.NotNull(await d.Db.Themes.GetAsync(theme.Id));
        Assert.True(File.Exists(theme.BackgroundImagePath));
        Assert.Contains(report.Skipped, i => i.Kind == ItemKinds.Song && i.Reason.Contains("used in service", StringComparison.Ordinal));
        Assert.Contains(report.Skipped, i => i.Kind == ItemKinds.Theme && i.Reason.Contains("used in service", StringComparison.Ordinal));
        Assert.Null(await d.Db.Sync.GetByCentralIdAsync(lib.Song));

        // Sending changes does not bring the deleted items back.
        await d.Engine.SetPushAsync(true);
        await d.SyncAsync();
        Assert.DoesNotContain(server.Pushed, p => p.Kind == ItemKinds.Song);
        Assert.Empty(server.OfKind(ItemKinds.Song));
        Assert.DoesNotContain(server.OfKind(ItemKinds.Theme), t => t.Name == "Evening");
    }

    [Fact]
    public async Task A_change_on_both_sides_keeps_the_local_version_as_a_copy()
    {
        var server = new FakeCentralServer();
        Library lib = Fill(server);
        await using TestDevice d = await CreateAsync(server);
        await d.SyncAsync();
        Song song = await d.SongAsync("Invented Song");
        await d.Db.Songs.SaveAsync(song with { Title = "My Song" });
        Theme theme = await d.ThemeAsync("Evening");
        await d.Db.Themes.SaveAsync(theme with { BackgroundColor = "#0000FF" });
        Service service = (await d.ServicesAsync()).Single();
        await d.Db.Services.SaveAsync(service with { Name = "My morning" });

        server.Put(ItemKinds.Song, "Their Song", Song("Their Song"), id: lib.Song);
        server.Put(ItemKinds.Theme, "Evening", Theme("Evening", lib.Media, "#00FF00"), id: lib.Theme);
        server.Put(ItemKinds.Service, "Their morning", Service("Their morning", ServiceStatus.Ready), id: lib.Service);
        SyncReport report = await d.SyncAsync();

        Assert.Equal(3, report.Conflicts.Count);
        Assert.Equal(song.Id, (await d.SongAsync("Their Song")).Id);
        Assert.NotEqual(song.Id, (await d.SongAsync("My Song (local copy)")).Id);
        Assert.Equal("#00FF00", (await d.ThemeAsync("Evening")).BackgroundColor);
        Assert.Equal("#0000FF", (await d.ThemeAsync("Evening (local copy)")).BackgroundColor);
        IReadOnlyList<Service> services = await d.ServicesAsync();
        Assert.Equal(["My morning (local copy)", "Their morning"], services.Select(s => s.Name).Order());
        Assert.Equal(service.Id, services.Single(s => s.Name == "Their morning").Id);
    }

    [Fact]
    public async Task A_local_edit_alone_is_left_alone()
    {
        var server = new FakeCentralServer();
        Fill(server);
        await using TestDevice d = await CreateAsync(server);
        await d.SyncAsync();
        await d.Db.Songs.SaveAsync((await d.SongAsync("Invented Song")) with { Title = "My Song" });
        // Connecting again reads everything once more.
        await d.Engine.DisconnectAsync();
        await d.Engine.ConnectAsync("https://central.example.org", "good-code", "Test computer");

        SyncReport report = await d.SyncAsync();

        Assert.Empty(report.Conflicts);
        Assert.Equal((0, 0), (report.Pulled, report.Updated));
        Assert.Equal("My Song", Assert.Single(await d.SongsAsync()).Title);
    }

    [Fact]
    public async Task Another_server_id_starts_again_without_duplicates()
    {
        var server = new FakeCentralServer();
        Fill(server);
        await using TestDevice d = await CreateAsync(server);
        await d.SyncAsync();

        server.ServerId = Guid.NewGuid().ToString("D");
        SyncReport report = await d.SyncAsync();

        Assert.Equal((0, 0, 0), (report.Pulled, report.Updated, report.Deleted));
        Assert.Empty(report.Conflicts);
        Assert.Single(await d.SongsAsync());
        Assert.Single(await d.ServicesAsync());
        Assert.Equal(2, (await d.Db.Themes.ListAsync()).Count);
    }

    [Fact]
    public async Task Applying_the_same_pages_twice_changes_nothing()
    {
        var server = new FakeCentralServer();
        Fill(server);
        await using TestDevice d = await CreateAsync(server);
        await d.SyncAsync();

        await d.Db.Settings.SetAsync(SyncSettingKeys.Cursor, "0");
        SyncReport report = await d.SyncAsync();

        Assert.Equal((0, 0, 0), (report.Pulled, report.Updated, report.Deleted));
        Assert.Single(await d.SongsAsync());
        Assert.Single(await d.ServicesAsync());
        Assert.Equal(2, (await d.Db.Themes.ListAsync()).Count);
    }

    [Fact]
    public async Task An_interrupted_run_is_finished_by_the_next_one()
    {
        var server = new FakeCentralServer { PageSize = 2, FailChangesCall = 2 };
        Fill(server);
        await using TestDevice d = await CreateAsync(server);

        SyncReport first = await d.Engine.SyncAsync();

        Assert.False(first.Completed);
        Assert.NotEmpty(first.Errors);
        Assert.Equal(2, first.Cursor);
        Assert.Equal("2", await d.Db.Settings.GetAsync(SyncSettingKeys.Cursor));
        Assert.Empty(await d.ServicesAsync()); // waits until everything is there

        await d.SyncAsync();

        Assert.Single(await d.SongsAsync());
        Assert.Equal(2, (await d.Db.Themes.ListAsync()).Count);
        Assert.Equal(4, Assert.Single(await d.ServicesAsync()).Items.Count);
        Assert.NotNull((await d.ThemeAsync("Evening")).BackgroundImagePath);
    }

    [Fact]
    public async Task A_lost_download_stops_the_run_and_a_missing_file_is_retried_later()
    {
        var server = new FakeCentralServer();
        Library lib = Fill(server);
        string picture = server.Get(lib.Media).Blob!.Hash;
        server.UnreachableBlob = picture;
        await using TestDevice d = await CreateAsync(server);

        SyncReport stopped = await d.Engine.SyncAsync();
        Assert.False(stopped.Completed);
        Assert.Equal(0, stopped.Cursor);

        server.UnreachableBlob = null;
        server.MissingBlobs.Add(picture);
        SyncReport partial = await d.Engine.SyncAsync();
        Assert.True(partial.Completed);
        Assert.Single(partial.Errors);
        Assert.Equal(5, partial.Cursor);
        Assert.Null((await d.ThemeAsync("Evening")).BackgroundImagePath);
        Assert.Equal(3, (await d.ServicesAsync()).Single().Items.Count);

        server.MissingBlobs.Clear();
        SyncReport done = await d.SyncAsync();
        Assert.Empty(done.Conflicts);
        Assert.NotNull((await d.ThemeAsync("Evening")).BackgroundImagePath);
        Assert.Equal(4, (await d.ServicesAsync()).Single().Items.Count);
    }

    [Fact]
    public async Task Draft_and_ready_add_and_remove_the_service()
    {
        var server = new FakeCentralServer();
        Guid id = server.Put(ItemKinds.Service, "Later", Service("Later", ServiceStatus.Draft));
        await using TestDevice d = await CreateAsync(server);
        await d.SyncAsync();
        Assert.Empty(await d.ServicesAsync());

        server.Put(ItemKinds.Service, "Later", Service("Later", ServiceStatus.Ready), id: id);
        await d.SyncAsync();
        Assert.Single(await d.ServicesAsync());

        server.Put(ItemKinds.Service, "Later", Service("Later", ServiceStatus.Draft), id: id);
        SyncReport report = await d.SyncAsync();
        Assert.Equal(1, report.Of(ItemKinds.Service).Deleted);
        Assert.Empty(await d.ServicesAsync());

        // A service that was changed here stays when it goes back to draft or is deleted.
        server.Put(ItemKinds.Service, "Later", Service("Later", ServiceStatus.Ready), id: id);
        await d.SyncAsync();
        Service local = (await d.ServicesAsync()).Single();
        await d.Db.Services.SaveAsync(local with { Name = "Changed here" });
        server.Put(ItemKinds.Service, "Later", Service("Later", ServiceStatus.Draft), id: id);
        await d.SyncAsync();
        Assert.Equal("Changed here", Assert.Single(await d.ServicesAsync()).Name);
        server.Delete(id);
        SyncReport deleted = await d.SyncAsync();
        Assert.Single(await d.ServicesAsync());
        Assert.Single(deleted.Skipped);
    }

    [Fact]
    public async Task Unresolved_references_are_reported_and_do_not_stop_the_run()
    {
        var server = new FakeCentralServer();
        server.Put(ItemKinds.Service, "Gaps", Service("Gaps", ServiceStatus.Ready,
            SongEntry(Guid.NewGuid()),
            new ServiceEntry { Id = "r", Kind = ServiceEntryKind.Bible, TranslationId = "TEST", Reference = "Nowhere 99" },
            new ServiceEntry { Id = "m", Kind = ServiceEntryKind.Media, MediaId = Guid.NewGuid() }));
        server.Put("poster", "Unknown kind", new { x = 1 });
        server.Put(ItemKinds.Song, "Broken", new { title = 7 });
        server.Put(ItemKinds.Song, "Fine", Song("Fine"));
        await using TestDevice d = await CreateAsync(server);

        SyncReport report = await d.SyncAsync();

        Service service = Assert.Single(await d.ServicesAsync());
        var text = Assert.IsType<TextSlidesItem>(Assert.Single(service.Items));
        Assert.Equal(("Nowhere 99", "Nowhere 99"), (text.Title, text.Slides.Single()));
        Assert.Equal(5, report.Skipped.Count);
        Assert.Equal("Fine", Assert.Single(await d.SongsAsync()).Title);
    }

    [Fact]
    public async Task Themes_with_blocks_travel_without_their_pictures_and_keep_the_pictures_of_this_computer()
    {
        var server = new FakeCentralServer();
        ThemeBlock picture = ThemeTemplates.NewBlock(ThemeBlockContent.Picture) with { Id = "logo" };
        Theme theme = ThemeTemplates.For(ThemeKind.Song)[0].Theme;
        theme = theme with { Name = "Blocks", Blocks = [.. theme.Blocks!, picture] };
        Guid id = Guid.NewGuid();
        server.Put(ItemKinds.Theme, "Blocks", ThemePayload.From(theme), id: id);
        await using TestDevice d = await CreateAsync(server);
        await d.SyncAsync();
        Theme local = await d.ThemeAsync("Blocks");
        Assert.Equal(ThemeKind.Song, local.Kind);
        Assert.Equal(theme.Blocks!, local.Blocks!);

        // A picture chosen here is not a change for the others, and a change by the others leaves it.
        await d.Db.Themes.SaveAsync(ThemeLayout.MapPictures(local, b => b.Id == "logo" ? "/pictures/logo.png" : null));
        server.Put(ItemKinds.Theme, "Blocks", ThemePayload.From(theme with { BackgroundColor = "#202020" }), id: id);
        SyncReport report = await d.SyncAsync();
        Assert.Empty(report.Conflicts);
        local = await d.ThemeAsync("Blocks");
        Assert.Equal("#202020", local.BackgroundColor);
        Assert.Equal("/pictures/logo.png", local.Blocks!.Single(b => b.Id == "logo").ImagePath);
    }

    [Fact]
    public async Task A_central_picture_in_a_block_is_downloaded_followed_and_removed()
    {
        var server = new FakeCentralServer();
        Guid media = server.Put(ItemKinds.Media, "logo.png", Picture(), Bytes("logo"));
        string blob = server.Get(media).Blob!.Hash;
        server.MissingBlobs.Add(blob);
        ThemeBlock logo = ThemeTemplates.NewBlock(ThemeBlockContent.Picture) with { Id = "logo", MediaId = media };
        Theme theme = ThemeTemplates.For(ThemeKind.Song)[0].Theme;
        theme = theme with { Name = "Blocks", Blocks = [.. theme.Blocks!, logo] };
        Guid id = server.Put(ItemKinds.Theme, "Blocks", ThemePayload.From(theme));
        await using TestDevice d = await CreateAsync(server, push: true);
        async Task<ThemeBlock> LogoAsync() => (await d.ThemeAsync("Blocks")).Blocks!.Single(b => b.Id == "logo");

        // Not here yet: the theme comes without it and does not go back.
        await d.Engine.SyncAsync();
        Assert.Equal((media, null), ((await LogoAsync()).MediaId, (await LogoAsync()).ImagePath));
        server.MissingBlobs.Clear();
        await d.SyncAsync();
        string file = (await LogoAsync()).ImagePath!;
        Assert.StartsWith(Path.Combine(d.Folder, "central-media"), file, StringComparison.Ordinal);
        Assert.Equal("logo", await File.ReadAllTextAsync(file));

        // The file of the media item is replaced: the block follows and the old file goes.
        server.Put(ItemKinds.Media, "logo.png", Picture(), Bytes("new logo"), media);
        await d.SyncAsync();
        Assert.Equal("new logo", await File.ReadAllTextAsync((await LogoAsync()).ImagePath!));
        await d.SyncAsync();
        Assert.False(File.Exists(file));

        // The picture is taken out of the block on the server.
        server.Put(ItemKinds.Theme, "Blocks", ThemePayload.From(theme with { Blocks = [.. theme.Blocks!.Select(b => b with { MediaId = null })] }), id: id);
        await d.SyncAsync();
        Assert.Equal((null, null), ((await LogoAsync()).MediaId, (await LogoAsync()).ImagePath));
        Assert.Empty(server.Pushed);
    }

    [Fact]
    public async Task A_deleted_picture_stays_in_a_block_that_shows_it()
    {
        var server = new FakeCentralServer();
        Guid media = server.Put(ItemKinds.Media, "logo.png", Picture(), Bytes("logo"));
        Theme theme = ThemeTemplates.For(ThemeKind.Song)[0].Theme;
        theme = theme with { Name = "Blocks", Blocks = [.. theme.Blocks!, ThemeTemplates.NewBlock(ThemeBlockContent.Picture) with { Id = "logo", MediaId = media }] };
        server.Put(ItemKinds.Theme, "Blocks", ThemePayload.From(theme));
        await using TestDevice d = await CreateAsync(server, push: true);
        await d.SyncAsync();

        server.Delete(media);
        await d.SyncAsync();
        await d.SyncAsync();
        Assert.True(File.Exists((await d.ThemeAsync("Blocks")).Blocks!.Single(b => b.Id == "logo").ImagePath));
        Assert.Empty(server.Pushed);
    }

    [Fact]
    public void Themes_without_blocks_keep_the_json_they_had_and_blocks_keep_theirs()
    {
        // The content hash is made of this JSON. A property that appears here makes every existing theme look changed.
        System.Text.Json.JsonElement theme = System.Text.Json.JsonSerializer.SerializeToElement(Pfc.Domain.Theme.Default, CentralJson.Options);
        Assert.Equal(
            ["approxCharsPerLine", "backgroundColor", "footerEnabled", "footerStyle", "id", "margins", "maxLinesPerSlide", "name", "text", "verticalAlignment"],
            theme.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));

        // Add a property to ThemeBlock only with [JsonIgnore] at its default value.
        System.Text.Json.JsonElement block = System.Text.Json.JsonSerializer.SerializeToElement(new ThemeBlock(), CentralJson.Options);
        Assert.Equal(
            ["audienceOnly", "borderWidth", "content", "cornerRadius", "height", "hidden", "id", "lineSpacing", "locked",
                "opacity", "padding", "pictureFit", "shrinkToFit", "uppercase", "verticalAlignment", "width", "x", "y"],
            block.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task After_an_update_the_blocks_that_the_older_version_dropped_come_back()
    {
        var server = new FakeCentralServer();
        Theme theme = ThemeTemplates.For(ThemeKind.Bible)[0].Theme with { Name = "Blocks", HideVerseNumbers = true };
        server.Put(ItemKinds.Theme, "Blocks", ThemePayload.From(theme), id: Guid.NewGuid());
        await using TestDevice d = await CreateAsync(server);
        await d.SyncAsync();

        // What an older version leaves behind: the theme and its hash without what it did not know.
        Theme stripped = await d.ThemeAsync("Blocks") with { Kind = ThemeKind.General, Blocks = null, TitleBlocks = null, HideVerseNumbers = false };
        await d.Db.Themes.SaveAsync(stripped);
        await d.Db.Sync.TransactionAsync(s =>
        {
            var link = s.GetLink(ItemKinds.Theme, stripped.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))!;
            s.UpsertLink(link with { ContentHash = CentralJson.ContentHash(ItemKinds.Theme, ThemePayload.From(stripped)) });
            s.SetSetting(SyncSettingKeys.AppVersion, "older");
            return true;
        });

        Assert.Empty((await d.SyncAsync()).Conflicts);
        Theme back = await d.ThemeAsync("Blocks");
        Assert.Equal((ThemeKind.Bible, true), (back.Kind, back.HideVerseNumbers));
        Assert.Equal(theme.Blocks!, back.Blocks!);
    }

    [Fact]
    public async Task After_an_update_the_central_picture_that_the_first_version_with_blocks_dropped_comes_back()
    {
        var server = new FakeCentralServer();
        Guid media = server.Put(ItemKinds.Media, "logo.png", Picture(), Bytes("logo"));
        Theme theme = ThemeTemplates.For(ThemeKind.Song)[0].Theme;
        theme = theme with { Name = "Blocks", Blocks = [.. theme.Blocks!, ThemeTemplates.NewBlock(ThemeBlockContent.Picture) with { Id = "logo", MediaId = media }] };
        server.Put(ItemKinds.Theme, "Blocks", ThemePayload.From(theme));
        await using TestDevice d = await CreateAsync(server);
        await d.SyncAsync();
        Theme stripped = ThemeLayout.MapBlocks(await d.ThemeAsync("Blocks"), b => b with { MediaId = null, ImagePath = null });
        await d.Db.Themes.SaveAsync(stripped);
        await d.Db.Sync.TransactionAsync(s =>
        {
            var link = s.GetLink(ItemKinds.Theme, stripped.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))!;
            s.UpsertLink(link with { ContentHash = CentralJson.ContentHash(ItemKinds.Theme, ThemePayload.From(stripped)) });
            s.SetSetting(SyncSettingKeys.AppVersion, "older");
            return true;
        });

        Assert.Empty((await d.SyncAsync()).Conflicts);
        Assert.True(File.Exists((await d.ThemeAsync("Blocks")).Blocks!.Single(b => b.Id == "logo").ImagePath));
    }
}
