// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Storage.Tests;

public class BibleTests
{
    private static MemoryStream Xml(string s) => new(Encoding.UTF8.GetBytes(s));

    [Fact]
    public async Task ImportsZefaniaAndLooksUpPassages()
    {
        await using var t = await TestDb.CreateAsync();
        Bible b = await t.Db.Bibles.ImportZefaniaAsync(Xml(TestDb.Zefania()), "TST");
        Assert.Equal("TST", b.TranslationId);
        Assert.Equal("Test Bible", b.Name);
        Assert.Equal("en", b.Language);
        Assert.Equal("Synthetic test data", b.LicenceNote);
        Assert.Equal(9, await t.Db.Bibles.CountVersesAsync("TST"));

        BiblePassage? p = await t.Db.Bibles.GetPassageAsync("TST", BibleReference.Parse("John 3:16-17"));
        Assert.Equal(["gamma sixteen", "gamma seventeen"], p!.Verses.Select(v => v.Text));
        Assert.Equal(["alpha one", "alpha two with styled text", "alpha three"], (await t.Db.Bibles.GetPassageAsync("TST", BibleReference.Parse("Gen 1")))!.Verses.Select(v => v.Text));
    }

    [Fact]
    public async Task PassageAcrossChaptersAndWholeRange()
    {
        await using var t = await TestDb.CreateAsync();
        await t.Db.Bibles.ImportZefaniaAsync(Xml(TestDb.Zefania()), "TST");
        BiblePassage? p = await t.Db.Bibles.GetPassageAsync("TST", BibleReference.Parse("Genesis 1:3-2:2"));
        Assert.Equal(["alpha three", "beta one", "beta two"], p!.Verses.Select(v => v.Text));
        Assert.Equal([(1, 3), (2, 1), (2, 2)], p.Verses.Select(v => (v.Chapter, v.Verse)));
        Assert.Equal(6, (await t.Db.Bibles.GetPassageAsync("TST", BibleReference.Parse("Gen 1-2")))!.Verses.Count);
        Assert.Empty((await t.Db.Bibles.GetPassageAsync("TST", BibleReference.Parse("Gen 5")))!.Verses);
        Assert.Null(await t.Db.Bibles.GetPassageAsync("NOPE", BibleReference.Parse("Gen 1")));
    }

    [Fact]
    public async Task ReimportReplacesAndLanguageIsNormalised()
    {
        await using var t = await TestDb.CreateAsync();
        await t.Db.Bibles.ImportZefaniaAsync(Xml(TestDb.Zefania("First", "DUT")), "X");
        Bible b = await t.Db.Bibles.ImportZefaniaAsync(Xml(TestDb.Zefania("Second", "DUT")), "X", name: "Override");
        Assert.Equal("Override", b.Name);
        Assert.Equal("nl", b.Language);
        Assert.Single(await t.Db.Bibles.ListAsync());
        Assert.Equal(9, await t.Db.Bibles.CountVersesAsync("X"));
        Assert.True(await t.Db.Bibles.DeleteAsync("X"));
        Assert.Equal(0, await t.Db.Bibles.CountVersesAsync("X"));
    }

    [Fact]
    public async Task ImportsAVerseStreamJoinsFragmentsAndReplaces()
    {
        await using var t = await TestDb.CreateAsync();
        BibleVerse[] verses =
        [
            new(43, 3, 16, " gamma sixteen "), new(1, 1, 1, "alpha part one"), new(1, 1, 1, "alpha part two"),
            new(0, 1, 1, "no such book"), new(67, 1, 1, "no such book"), new(1, 0, 1, "no chapter"), new(1, 1, 0, "no verse"), new(1, 1, 2, "  "),
        ];
        Bible b = await t.Db.Bibles.ImportVersesAsync(new Bible(" VS ", "Verse stream", "pt-BR", "Synthetic licence"), verses);
        Assert.Equal(new Bible("VS", "Verse stream", "pt", "Synthetic licence"), b);
        Assert.Equal(2, await t.Db.Bibles.CountVersesAsync("VS"));
        Assert.Equal("alpha part one alpha part two", (await t.Db.Bibles.GetPassageAsync("VS", BibleReference.Parse("Gen 1:1")))!.Verses[0].Text);
        Assert.Equal("gamma sixteen", (await t.Db.Bibles.GetPassageAsync("VS", BibleReference.Parse("John 3:16")))!.Verses[0].Text);

        await t.Db.Bibles.ImportVersesAsync(new Bible("VS", "Second", "en", null), [new BibleVerse(1, 1, 1, "replaced")]);
        Assert.Equal("Second", Assert.Single(await t.Db.Bibles.ListAsync()).Name);
        Assert.Equal(1, await t.Db.Bibles.CountVersesAsync("VS"));
    }

    [Fact]
    public async Task AFailedVerseStreamLeavesTheLibraryAsItWas()
    {
        await using var t = await TestDb.CreateAsync();
        await t.Db.Bibles.ImportVersesAsync(new Bible("VS", "Kept", "en", null), [new BibleVerse(1, 1, 1, "kept")]);
        static IEnumerable<BibleVerse> Failing()
        {
            yield return new BibleVerse(1, 1, 1, "new");
            throw new InvalidDataException("broken source");
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => t.Db.Bibles.ImportVersesAsync(new Bible("VS", "New", "en", null), Failing()));
        await Assert.ThrowsAsync<StorageException>(() => t.Db.Bibles.ImportVersesAsync(new Bible("VS", "New", "en", null), []));
        Assert.Equal("Kept", (await t.Db.Bibles.GetAsync("VS"))!.Name);
        Assert.Equal("kept", (await t.Db.Bibles.GetPassageAsync("VS", BibleReference.Parse("Gen 1:1")))!.Verses[0].Text);
    }

    [Fact]
    public async Task RejectsFilesWithoutVerses()
    {
        await using var t = await TestDb.CreateAsync();
        await Assert.ThrowsAsync<StorageException>(() => t.Db.Bibles.ImportZefaniaAsync(Xml("<XMLBIBLE></XMLBIBLE>"), "E"));
        Assert.Empty(await t.Db.Bibles.ListAsync());
    }

    [Fact]
    public async Task ImportsALargeBibleQuickly()
    {
        var sb = new StringBuilder("<XMLBIBLE biblename=\"Big\">");
        for (int b = 1; b <= 66; b++)
        {
            sb.Append($"<BIBLEBOOK bnumber=\"{b}\">");
            for (int c = 1; c <= 20; c++)
            {
                sb.Append($"<CHAPTER cnumber=\"{c}\">");
                for (int v = 1; v <= 24; v++)
                {
                    sb.Append($"<VERS vnumber=\"{v}\">synthetic verse text {b} {c} {v}</VERS>");
                }

                sb.Append("</CHAPTER>");
            }

            sb.Append("</BIBLEBOOK>");
        }

        sb.Append("</XMLBIBLE>");
        await using var t = await TestDb.CreateAsync();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await t.Db.Bibles.ImportZefaniaAsync(Xml(sb.ToString()), "BIG");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20));
        Assert.Equal(66 * 20 * 24, await t.Db.Bibles.CountVersesAsync("BIG"));
        Assert.Equal("synthetic verse text 43 3 16", (await t.Db.Bibles.GetPassageAsync("BIG", BibleReference.Parse("John 3:16")))!.Verses[0].Text);
    }
}
