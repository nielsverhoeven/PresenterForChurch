// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Storage.Tests;

/// <summary>The songbooks of the library as sources: which there are, what is in one, and searching inside one.</summary>
public class SongbookTests
{
    private static async Task<TestDb> FilledAsync()
    {
        TestDb t = await TestDb.CreateAsync();
        await t.Db.Songs.SaveManyAsync(
        [
            TestDb.Song("Placeholder gamma", songbook: "Hymns", number: 12),
            TestDb.Song("Placeholder alpha", songbook: "Hymns", number: 3),
            TestDb.Song("Placeholder beta", songbook: "hymns", number: 7),
            TestDb.Song("Placeholder delta", songbook: "Psalms", number: 3),
            TestDb.Song("Placeholder loose", "a line about morning"),
        ]);
        return t;
    }

    [Fact]
    public async Task SongbooksAreListedWithTheirCounts()
    {
        await using TestDb t = await FilledAsync();
        IReadOnlyList<SongbookSummary> books = await t.Db.Songs.ListSongbooksAsync();

        // Songs without a songbook are in none of them; spelling in capitals or not is one songbook.
        Assert.Equal(2, books.Count);
        Assert.Equal(3, books.Single(b => string.Equals(b.Name, "Hymns", StringComparison.OrdinalIgnoreCase)).Count);
        Assert.Equal(1, books.Single(b => b.Name == "Psalms").Count);
    }

    [Fact]
    public async Task ASongbookListsItsSongsByNumber()
    {
        await using TestDb t = await FilledAsync();
        IReadOnlyList<SongSummary> hymns = await t.Db.Songs.ListBySongbookAsync("Hymns");
        Assert.Equal([3, 7, 12], hymns.Select(s => s.SongbookNumber));
        Assert.Equal(["Placeholder alpha", "Placeholder beta", "Placeholder gamma"], hymns.Select(s => s.Title));

        Assert.Equal(["Placeholder beta"], (await t.Db.Songs.ListBySongbookAsync("Hymns", skip: 1, take: 1)).Select(s => s.Title));
        Assert.Empty(await t.Db.Songs.ListBySongbookAsync("No such book"));
    }

    [Fact]
    public async Task SearchingInsideASongbookLeavesTheOthersOut()
    {
        await using TestDb t = await FilledAsync();
        Assert.Equal(5, (await t.Db.Songs.SearchInSongbookAsync("placeholder", null)).Count);
        Assert.Equal(3, (await t.Db.Songs.SearchInSongbookAsync("placeholder", "Hymns")).Count);
        Assert.Equal(["Placeholder delta"], (await t.Db.Songs.SearchInSongbookAsync("placeholder", "Psalms")).Select(s => s.Title));
        Assert.Empty(await t.Db.Songs.SearchInSongbookAsync("morning", "Psalms"));

        // A bare number inside a songbook is the song with that number there.
        IReadOnlyList<SongSummary> three = await t.Db.Songs.SearchInSongbookAsync("3", "Hymns");
        Assert.Equal("Placeholder alpha", three[0].Title);
        Assert.DoesNotContain(three, s => s.Title == "Placeholder delta");
    }
}
