// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;
using Pfc.Central.Contracts;
using Pfc.Domain;
using Xunit;

namespace Pfc.Sync.Tests;

/// <summary>Pictures in the blocks of a theme: several computers, an open editor and a server that refuses.</summary>
public class BlockPictureTests
{
    private const string Name = "Logo look";
    private static readonly byte[] Bytes = [1, 2, 3, 4, 5];

    private static async Task<Theme> WithPictureAsync(TestDevice device, bool background = false)
    {
        string path = Path.Combine(device.Folder, "logo.png");
        await File.WriteAllBytesAsync(path, Bytes);
        Theme theme = ThemeTemplates.For(ThemeKind.Song)[0].Theme;
        return theme with
        {
            Name = Name,
            BackgroundImagePath = background ? path : null,
            Blocks = [.. theme.Blocks!, ThemeTemplates.NewBlock(ThemeBlockContent.Picture) with { Id = "logo", ImagePath = path }],
        };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_same_theme_on_two_computers_stays_one(bool background)
    {
        var server = new FakeCentralServer();
        await using TestDevice a = await TestDevice.CreateAsync(server, push: true);
        await using TestDevice b = await TestDevice.CreateAsync(server, push: true);
        await a.Db.Themes.SaveAsync(await WithPictureAsync(a, background));
        await b.Db.Themes.SaveAsync(await WithPictureAsync(b, background));
        await a.SyncAsync();
        await b.SyncAsync();
        await a.SyncAsync();

        Assert.Single(server.OfKind(ItemKinds.Theme), t => t.Name == Name);
        Assert.Single(server.OfKind(ItemKinds.Media));
        foreach (TestDevice device in new[] { a, b })
        {
            Theme theme = Assert.Single(await device.Db.Themes.ListAsync(), t => t.Name == Name);
            Assert.NotNull(theme.Blocks![^1].MediaId);
            Assert.True(File.Exists(theme.Blocks[^1].ImagePath));
        }
    }

    [Fact]
    public async Task A_theme_that_an_older_version_sent_without_its_picture_matches_too()
    {
        var server = new FakeCentralServer();
        await using TestDevice a = await TestDevice.CreateAsync(server, push: true);
        Theme theme = await WithPictureAsync(a);
        await a.Db.Themes.SaveAsync(theme);
        server.Put(ItemKinds.Theme, Name, ThemePayload.From(theme));
        await a.SyncAsync();

        Assert.Single(server.OfKind(ItemKinds.Theme), t => t.Name == Name);
        Assert.NotNull((await a.ThemeAsync(Name)).Blocks![^1].MediaId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_open_editor_can_save_after_the_sync_took_its_pictures(bool background)
    {
        var server = new FakeCentralServer();
        await using TestDevice a = await TestDevice.CreateAsync(server, push: true);
        long id = await a.Db.Themes.SaveAsync(await WithPictureAsync(a, background));
        Theme loaded = (await a.Db.Themes.GetAsync(id))!;
        await a.SyncAsync();

        LocalSave saved = await LocalEdits.SaveThemeAsync(a.Db, loaded, loaded with { MaxLinesPerSlide = 3 });
        Assert.Equal((id, false), (saved.Id, saved.SavedAsCopy));
        Theme stored = (await a.Db.Themes.GetAsync(id))!;
        Assert.Equal(3, stored.MaxLinesPerSlide);
        Assert.NotNull(stored.Blocks![^1].MediaId);
        await a.SyncAsync();
        Assert.Single(server.OfKind(ItemKinds.Media));

        // Another picture that came from the server is a change, and the edit does not overwrite it.
        await a.Db.Themes.SaveAsync(ThemeLayout.MapBlocks(stored, b => b.Id == "logo" ? b with { MediaId = Guid.NewGuid(), ImagePath = null } : b));
        Assert.True((await LocalEdits.SaveThemeAsync(a.Db, loaded, loaded with { MaxLinesPerSlide = 4 })).SavedAsCopy);
    }

    [Fact]
    public async Task A_picture_that_was_refused_is_offered_again()
    {
        var server = new FakeCentralServer();
        await using TestDevice a = await TestDevice.CreateAsync(server, push: true);
        string file = Convert.ToHexStringLower(SHA256.HashData(Bytes)) + ".png";
        server.Reject.Add(file);
        await a.Db.Themes.SaveAsync(await WithPictureAsync(a));
        await a.Engine.SyncAsync();
        Assert.Null((await a.ThemeAsync(Name)).Blocks![^1].MediaId);
        Assert.NotNull((await a.ThemeAsync(Name)).Blocks![^1].ImagePath);

        server.Reject.Clear();
        await a.SyncAsync();
        SyncItem media = Assert.Single(server.OfKind(ItemKinds.Media));
        Assert.Equal(media.Id, (await a.ThemeAsync(Name)).Blocks![^1].MediaId);
    }

    [Fact]
    public async Task A_missing_picture_is_reported_once()
    {
        var server = new FakeCentralServer();
        await using TestDevice a = await TestDevice.CreateAsync(server, push: true);
        Theme theme = await WithPictureAsync(a);
        File.Delete(theme.Blocks![^1].ImagePath!);
        await a.Db.Themes.SaveAsync(theme);
        Assert.Single((await a.Engine.SyncAsync()).Skipped);
        Assert.Empty((await a.Engine.SyncAsync()).Skipped);
    }
}
