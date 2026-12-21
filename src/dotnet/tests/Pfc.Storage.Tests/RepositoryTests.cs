// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Storage.Tests;

public class RepositoryTests
{
    [Fact]
    public async Task SettingsRoundTrip()
    {
        await using var t = await TestDb.CreateAsync();
        Assert.Null(await t.Db.Settings.GetAsync("x"));
        await t.Db.Settings.SetAsync("x", "1");
        await t.Db.Settings.SetAsync("x", "2");
        await t.Db.Settings.SetAsync("y", "z");
        Assert.Equal("2", await t.Db.Settings.GetAsync("x"));
        Assert.Equal(2, (await t.Db.Settings.GetAllAsync()).Count(kv => kv.Key is "x" or "y"));
        await t.Db.Settings.DeleteAsync("x");
        Assert.Null(await t.Db.Settings.GetAsync("x"));
    }

    [Fact]
    public async Task ThemesRoundTripAndDefault()
    {
        await using var t = await TestDb.CreateAsync();
        Theme seeded = await t.Db.Themes.GetDefaultAsync();
        Assert.Equal(Theme.Default.Text, seeded.Text);
        Assert.True(seeded.Id > 0);
        var custom = Theme.Default with
        {
            Name = "Light",
            BackgroundColor = "#FFFFFF",
            MaxLinesPerSlide = 6,
            Text = new TextStyle("Serif", 80, "#000000", true, true, TextAlignment.Left, null, new TextOutline(2, "#FFFFFF")),
        };
        long id = await t.Db.Themes.SaveAsync(custom);
        Theme loaded = (await t.Db.Themes.GetAsync(id))!;
        Assert.Equal(id, loaded.Id);
        Assert.Equal(custom.Text, loaded.Text with { });
        Assert.Equal(6, loaded.MaxLinesPerSlide);
        await t.Db.Themes.SetDefaultAsync(id);
        Assert.Equal("Light", (await t.Db.Themes.GetDefaultAsync()).Name);
        await t.Db.Themes.SaveAsync(loaded with { Name = "Light 2" });
        Assert.Equal("Light 2", (await t.Db.Themes.GetAsync(id))!.Name);
        Assert.Equal(2, (await t.Db.Themes.ListAsync()).Count);
        Assert.True(await t.Db.Themes.DeleteAsync(id));
        await Assert.ThrowsAsync<StorageException>(() => t.Db.Themes.DeleteAsync(seeded.Id));
    }

    [Fact]
    public async Task ServicesRoundTripWithAllItemKinds()
    {
        await using var t = await TestDb.CreateAsync();
        var service = new Service
        {
            Name = "Sunday",
            Date = new DateOnly(2026, 12, 20),
            Items =
            [
                new TextSlidesItem("Welcome", ["Hello", "World"]),
                new SongItem(3, "Live") { ThemeId = 1 },
                new BiblePassageItem("NBV21", BibleReference.Parse("Joh 3:16-21")),
                new ImageItem("/m/x.png", "X"),
            ],
        };
        long id = await t.Db.Services.SaveAsync(service);
        Service loaded = (await t.Db.Services.GetAsync(id))!;
        Assert.Equal("Sunday", loaded.Name);
        Assert.Equal(new DateOnly(2026, 12, 20), loaded.Date);
        Assert.Equal(4, loaded.Items.Count);
        Assert.Equal(service.Items[1], loaded.Items[1]);
        Assert.Equal(service.Items[2], loaded.Items[2]);
        Assert.Equal(service.Items.Select(i => i.Id), loaded.Items.Select(i => i.Id));

        await t.Db.Services.SaveAsync(loaded with { Items = loaded.Items.Take(2).ToArray() });
        Assert.Equal(2, (await t.Db.Services.GetAsync(id))!.Items.Count);
        ServiceSummary s = Assert.Single(await t.Db.Services.ListAsync());
        Assert.Equal(2, s.ItemCount);
        Assert.True(await t.Db.Services.DeleteAsync(id));
        Assert.Null(await t.Db.Services.GetAsync(id));
    }

    [Fact]
    public async Task RemoteDevicesStoreOnlyTheTokenHash()
    {
        await using var t = await TestDb.CreateAsync();
        string token = "secret-token-value";
        var dev = new RemoteDevice("d1", "Pastor's phone", RemoteRole.Remote, RemoteDeviceRepository.HashToken(token), DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), null, null);
        await t.Db.Devices.AddAsync(dev);
        RemoteDevice? found = await t.Db.Devices.FindByTokenAsync(token);
        Assert.Equal(dev, found);
        Assert.NotEqual(token, found!.TokenHash);
        Assert.Equal(64, found.TokenHash.Length);
        Assert.Null(await t.Db.Devices.FindByTokenAsync("wrong"));
        await t.Db.Devices.TouchAsync("d1", DateTimeOffset.FromUnixTimeSeconds(1_700_000_100));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_700_000_100), (await t.Db.Devices.GetAsync("d1"))!.LastSeenAt);
        Assert.True(await t.Db.Devices.RevokeAsync("d1", DateTimeOffset.FromUnixTimeSeconds(1_700_000_200)));
        Assert.False(await t.Db.Devices.RevokeAsync("d1", DateTimeOffset.FromUnixTimeSeconds(1_700_000_300)));
        RemoteDevice revoked = (await t.Db.Devices.FindByTokenAsync(token))!;
        Assert.False(revoked.IsActive);
        Assert.Single(await t.Db.Devices.ListAsync());
    }

    [Fact]
    public async Task CompileServiceFromStorage()
    {
        await using var t = await TestDb.CreateAsync();
        long songId = await t.Db.Songs.SaveAsync(TestDb.Song("Stored Hymn", ccli: "999"));
        await t.Db.Bibles.ImportZefaniaAsync(new MemoryStream(Encoding.UTF8.GetBytes(TestDb.Zefania())), "TST");
        await t.Db.Settings.SetAsync(SettingKeys.CcliLicenceNumber, "LIC-1");
        long themeId = await t.Db.Themes.SaveAsync(Theme.Default with { Name = "Two lines", MaxLinesPerSlide = 1 });
        var service = new Service
        {
            Id = 1,
            Name = "S",
            Items =
            [
                new SongItem(songId) { ThemeId = themeId },
                new BiblePassageItem("TST", BibleReference.Parse("John 3:16-18")),
                new BiblePassageItem("MISSING", BibleReference.Parse("John 3:16")),
                new SongItem(12345),
            ],
        };
        CompiledService c = await t.Db.CompileServiceAsync(service);
        Assert.Equal(["V1", "V1b", "R", "R"], c.Items[0].Slides.Select(s => s.Label));
        Assert.Contains("licence # LIC-1", c.Items[0].Slides[0].Footer);
        Assert.Equal(songId, c.Items[0].SongId);
        Assert.Equal(3, c.Items[1].Slides.Count > 0 ? c.Items[1].Slides.SelectMany(s => s.Text.Split('\n')).Count() : 0);
        Assert.Empty(c.Items[2].Slides);
        Assert.NotNull(c.Items[2].Problem);
        Assert.NotNull(c.Items[3].Problem);
    }
}
