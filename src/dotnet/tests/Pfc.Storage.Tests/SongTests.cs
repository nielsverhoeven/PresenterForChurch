// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Storage.Tests;

public class SongTests
{
    [Fact]
    public async Task SaveAndGetRoundTrip()
    {
        await using var t = await TestDb.CreateAsync();
        long id = await t.Db.Songs.SaveAsync(TestDb.Song("Roundtrip Song", ccli: "42", songbook: "Psalm", number: 7, source: "legacy:1"));
        Song? s = await t.Db.Songs.GetAsync(id);
        Assert.NotNull(s);
        Assert.Equal("Roundtrip Song", s.Title);
        Assert.Equal(["Test Author"], s.Authors);
        Assert.Equal("42", s.CcliNumber);
        Assert.Equal("Psalm", s.Songbook);
        Assert.Equal(7, s.SongbookNumber);
        Assert.Equal("legacy:1", s.SourceKey);
        Assert.Equal(2, s.Sections.Count);
        Assert.Equal("V1", s.Sections[0].Label);
        Assert.Equal("Live", s.DefaultArrangement);
        Assert.Equal(["V1", "R", "R"], s.Arrangements[0].SectionLabels);
        Assert.Null(await t.Db.Songs.GetAsync(999));
    }

    [Fact]
    public async Task UpdateKeepsIdAndReplacesContentAndSearchIndex()
    {
        await using var t = await TestDb.CreateAsync();
        long id = await t.Db.Songs.SaveAsync(TestDb.Song("Old Title"));
        await t.Db.Songs.SaveAsync(TestDb.Song("New Title") with { Id = id });
        Assert.Equal(1, await t.Db.Songs.CountAsync());
        Assert.Equal("New Title", (await t.Db.Songs.GetAsync(id))!.Title);
        Assert.Empty(await t.Db.Songs.SearchAsync("old"));
        Assert.Single(await t.Db.Songs.SearchAsync("new"));
    }

    [Fact]
    public async Task UpdatingUnknownIdFails()
    {
        await using var t = await TestDb.CreateAsync();
        await Assert.ThrowsAsync<StorageException>(() => t.Db.Songs.SaveAsync(TestDb.Song("X") with { Id = 77 }));
    }

    [Fact]
    public async Task SourceKeyMakesSaveIdempotent()
    {
        await using var t = await TestDb.CreateAsync();
        SongSaveResult[] first = await t.Db.Songs.SaveManyAsync([TestDb.Song("A", source: "legacy:1"), TestDb.Song("B", source: "legacy:2")]);
        SongSaveResult[] second = await t.Db.Songs.SaveManyAsync([TestDb.Song("A2", source: "legacy:1"), TestDb.Song("B", source: "legacy:2")]);
        Assert.All(first, r => Assert.True(r.Created));
        Assert.All(second, r => Assert.False(r.Created));
        Assert.Equal(first.Select(r => r.Id), second.Select(r => r.Id));
        Assert.Equal(2, await t.Db.Songs.CountAsync());
        Assert.Equal(first[0].Id, await t.Db.Songs.FindIdBySourceKeyAsync("legacy:1"));
        Assert.Null(await t.Db.Songs.FindIdBySourceKeyAsync("legacy:9"));
        Assert.Equal("A2", (await t.Db.Songs.GetAsync(first[0].Id))!.Title);
    }

    [Fact]
    public async Task DeleteRemovesSongAndSearchRow()
    {
        await using var t = await TestDb.CreateAsync();
        long id = await t.Db.Songs.SaveAsync(TestDb.Song("Delete Me"));
        Assert.True(await t.Db.Songs.DeleteAsync(id));
        Assert.False(await t.Db.Songs.DeleteAsync(id));
        Assert.Empty(await t.Db.Songs.SearchAsync("delete"));
    }

    [Fact]
    public async Task ListIsOrderedByTitle()
    {
        await using var t = await TestDb.CreateAsync();
        await t.Db.Songs.SaveManyAsync([TestDb.Song("banana"), TestDb.Song("Apple"), TestDb.Song("cherry")]);
        Assert.Equal(["Apple", "banana", "cherry"], (await t.Db.Songs.ListAsync()).Select(s => s.Title));
        Assert.Equal(["banana"], (await t.Db.Songs.ListAsync(skip: 1, take: 1)).Select(s => s.Title));
        Assert.Equal(3, (await t.Db.Songs.GetManyAsync((await t.Db.Songs.ListAsync()).Select(s => s.Id))).Count);
    }
}
