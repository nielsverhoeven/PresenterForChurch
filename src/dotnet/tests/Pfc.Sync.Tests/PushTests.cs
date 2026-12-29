// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Contracts;
using Pfc.Domain;
using Pfc.Storage;
using Pfc.Sync;
using static Pfc.Sync.Tests.TestDevice;

namespace Pfc.Sync.Tests;

public class PushTests
{
    private static Song Local(string title) => Song(title).ToSong();

    [Fact]
    public async Task Nothing_is_sent_without_the_switch_or_the_right()
    {
        var server = new FakeCentralServer();
        await using TestDevice off = await CreateAsync(server);
        await off.Db.Songs.SaveAsync(Local("Mine"));
        await off.SyncAsync();

        server.CanWrite = false;
        await off.Engine.SetPushAsync(true);
        await off.SyncAsync();

        Assert.Empty(server.Pushed);
        Assert.False((await off.Engine.GetSettingsAsync()).CanWrite);
    }

    [Fact]
    public async Task New_and_changed_items_are_sent_and_come_back_as_nothing()
    {
        var server = new FakeCentralServer();
        await using TestDevice d = await CreateAsync(server, push: true);
        long id = await d.Db.Songs.SaveAsync(Local("Mine"));

        SyncReport first = await d.SyncAsync();
        Assert.Equal(1, first.Of(ItemKinds.Song).Pushed);
        Assert.Equal(0, first.Of(ItemKinds.Theme).Pushed); // the built-in theme is not sent
        Assert.All(server.Pushed, p => Assert.Equal(0, p.BaseRevision));

        server.Pushed.Clear();
        SyncReport echo = await d.SyncAsync();
        Assert.Empty(server.Pushed);
        Assert.Empty(echo.Conflicts);
        Assert.Equal((0, 0, 0, 0), (echo.Pulled, echo.Updated, echo.Deleted, echo.Pushed));

        long revision = server.OfKind(ItemKinds.Song).Single().Revision;
        await d.Db.Songs.SaveAsync((await d.Db.Songs.GetAsync(id))! with { Title = "Mine, changed" });
        SyncReport changed = await d.SyncAsync();
        Assert.Equal(1, changed.Pushed);
        Assert.Equal(revision, Assert.Single(server.Pushed).BaseRevision);
        Assert.Equal("Mine, changed", server.OfKind(ItemKinds.Song).Single().Name);

        SyncReport after = await d.SyncAsync();
        Assert.Empty(after.Conflicts);
        Assert.Single(await d.SongsAsync());
    }

    [Fact]
    public async Task A_conflict_takes_the_server_version_and_keeps_a_copy_for_later()
    {
        var server = new FakeCentralServer();
        Guid id = server.Put(ItemKinds.Song, "Shared", Song("Shared"));
        await using TestDevice d = await CreateAsync(server, push: true);
        await d.SyncAsync();
        await d.Db.Songs.SaveAsync((await d.SongAsync("Shared")) with { Title = "Edited here" });
        // The server changes between the pull and the push.
        server.BeforePush = () => server.Put(ItemKinds.Song, "Edited there", Song("Edited there"), id: id);
        server.Pushed.Clear();

        SyncReport report = await d.SyncAsync();

        Assert.Equal("Edited here", Assert.Single(report.Conflicts).Name);
        Assert.Equal(["Edited here (local copy)", "Edited there"], (await d.SongsAsync()).Select(s => s.Title).Order());
        Assert.Single(server.OfKind(ItemKinds.Song)); // the copy is not sent in the same run

        await d.SyncAsync();
        await d.SyncAsync();
        Assert.Single(server.OfKind(ItemKinds.Song)); // nor in a later one, while it is unchanged
        await d.Db.Songs.SaveAsync((await d.SongAsync("Edited here (local copy)")) with { Title = "Adopted" });
        await d.SyncAsync();
        Assert.Equal(2, server.OfKind(ItemKinds.Song).Count());
    }

    [Fact]
    public async Task A_lost_answer_does_not_make_duplicates()
    {
        var server = new FakeCentralServer();
        await using TestDevice d = await CreateAsync(server, push: true);
        await d.Db.Songs.SaveAsync(Local("Mine"));
        server.LosePushAnswer = true;

        SyncReport lost = await d.Engine.SyncAsync();
        Assert.False(lost.Completed);

        await d.SyncAsync();
        await d.SyncAsync();

        Assert.Single(server.OfKind(ItemKinds.Song));
        Assert.Empty(server.OfKind(ItemKinds.Theme));
        Assert.Single(await d.SongsAsync());
        Assert.Single(await d.Db.Themes.ListAsync());
    }

    [Fact]
    public async Task A_rejected_item_is_reported_and_tried_again()
    {
        var server = new FakeCentralServer();
        server.Reject.Add("Refused");
        await using TestDevice d = await CreateAsync(server, push: true);
        await d.Db.Songs.SaveAsync(Local("Refused"));

        SyncReport report = await d.SyncAsync();

        Assert.Contains(report.Skipped, i => i.Name == "Refused");
        Assert.Empty(server.OfKind(ItemKinds.Song));
        server.Reject.Clear();
        Assert.Equal(1, (await d.SyncAsync()).Pushed);
    }

    [Fact]
    public async Task A_local_background_is_uploaded_as_media_before_its_theme()
    {
        var server = new FakeCentralServer();
        await using TestDevice d = await CreateAsync(server, push: true);
        string picture = Path.Combine(d.Folder, "wall.jpg");
        await File.WriteAllBytesAsync(picture, Bytes("not really a picture"));
        await d.Db.Themes.SaveAsync(Pfc.Domain.Theme.Default with { Name = "Wall", BackgroundImagePath = picture });

        SyncReport report = await d.SyncAsync();

        Assert.Equal(1, report.Of(ItemKinds.Media).Pushed);
        Assert.Equal(ItemKinds.Media, server.Pushed[0].Kind);
        SyncItem media = server.OfKind(ItemKinds.Media).Single();
        SyncItem theme = server.OfKind(ItemKinds.Theme).Single(t => t.Name == "Wall");
        Assert.Equal(media.Id, CentralJson.Read<ThemePayload>(theme.Payload)!.BackgroundMediaId);
        string now = (await d.ThemeAsync("Wall")).BackgroundImagePath!;
        Assert.StartsWith(Path.Combine(d.Folder, "central-media"), now, StringComparison.Ordinal);

        server.Pushed.Clear();
        SyncReport again = await d.SyncAsync();
        Assert.Empty(server.Pushed);
        Assert.Empty(again.Conflicts);
        Assert.Equal(now, (await d.ThemeAsync("Wall")).BackgroundImagePath);

        // A second computer gets the theme with its picture and sends nothing about it.
        await using TestDevice other = await CreateAsync(server);
        await other.SyncAsync();
        Assert.True(File.Exists((await other.ThemeAsync("Wall")).BackgroundImagePath));
    }

    [Fact]
    public async Task A_picture_in_a_block_is_uploaded_as_media()
    {
        var server = new FakeCentralServer();
        await using TestDevice d = await CreateAsync(server, push: true);
        string picture = Path.Combine(d.Folder, "logo.png");
        await File.WriteAllBytesAsync(picture, Bytes("logo"));
        Theme template = ThemeTemplates.For(ThemeKind.Song)[0].Theme;
        ThemeBlock Block(string id) => ThemeTemplates.NewBlock(ThemeBlockContent.Picture) with { Id = id };
        await d.Db.Themes.SaveAsync(template with { Name = "Logo", Blocks = [.. template.Blocks!, Block("a"), Block("b")] });
        await d.SyncAsync();

        // Chosen later on, in a theme the server knows already; two blocks with one file are one media item.
        await d.Db.Themes.SaveAsync(ThemeLayout.MapPictures(await d.ThemeAsync("Logo"), _ => picture));
        await d.SyncAsync();
        SyncItem media = Assert.Single(server.OfKind(ItemKinds.Media));
        Theme sent = CentralJson.Read<ThemePayload>(server.OfKind(ItemKinds.Theme).Single(t => t.Name == "Logo").Payload)!.Theme;
        Assert.All(sent.Blocks!.TakeLast(2), b => Assert.Equal((media.Id, null), (b.MediaId, b.ImagePath)));

        server.Pushed.Clear();
        SyncReport again = await d.SyncAsync();
        Assert.Empty(server.Pushed);
        Assert.Empty(again.Conflicts);
        await using TestDevice other = await CreateAsync(server);
        await other.SyncAsync();
        Assert.True(File.Exists((await other.ThemeAsync("Logo")).Blocks![^1].ImagePath));

        // A file that is gone is reported; the theme goes without it.
        await d.Db.Themes.SaveAsync(ThemeLayout.MapBlocks(await d.ThemeAsync("Logo"), b => b.Id == "a" ? b with { ImagePath = picture + ".gone", MediaId = null } : b));
        Assert.Contains((await d.SyncAsync()).Skipped, i => i.Reason.Contains("block", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_theme_waiting_for_its_background_keeps_the_reference_when_sent()
    {
        var server = new FakeCentralServer();
        Guid media = server.Put(ItemKinds.Media, "picture.png", Picture(), Bytes("picture"));
        server.MissingBlobs.Add(server.Get(media).Blob!.Hash);
        Guid theme = server.Put(ItemKinds.Theme, "Waiting", Theme("Waiting", media));
        await using TestDevice d = await CreateAsync(server, push: true);
        await d.Engine.SyncAsync();
        await d.Db.Themes.SaveAsync((await d.ThemeAsync("Waiting")) with { BackgroundColor = "#222222" });

        await d.Engine.SyncAsync();

        ThemePayload sent = CentralJson.Read<ThemePayload>(server.Get(theme).Payload)!;
        Assert.Equal(("#222222", (Guid?)media), (sent.Theme.BackgroundColor, sent.BackgroundMediaId));
    }

    [Fact]
    public async Task More_items_than_one_batch_are_sent_in_batches()
    {
        var server = new FakeCentralServer();
        await using TestDevice d = await CreateAsync(server, push: true);
        await d.Db.Songs.SaveManyAsync(Enumerable.Range(1, SyncProtocol.MaxPushItems + 5).Select(i => Local("Song " + i)));

        SyncReport report = await d.SyncAsync();

        Assert.Equal(SyncProtocol.MaxPushItems + 5, report.Of(ItemKinds.Song).Pushed);
    }
}
