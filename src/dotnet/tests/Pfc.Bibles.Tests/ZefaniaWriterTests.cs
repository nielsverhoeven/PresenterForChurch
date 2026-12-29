// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;

namespace Pfc.Bibles.Tests;

public sealed class ZefaniaWriterTests
{
    private static readonly Bible Bible = new("TST", "Synthetic <A&B>", "de", "CC BY 4.0. © Someone.");

    private static byte[] Write(IEnumerable<BibleVerse> verses)
    {
        using var stream = new MemoryStream();
        ZefaniaWriter.Write(stream, Bible, verses);
        return stream.ToArray();
    }

    [Theory]
    [InlineData(BibleFileFormat.Usfx, Fixtures.Usfx)]
    [InlineData(BibleFileFormat.Osis, Fixtures.OsisContainers)]
    [InlineData(BibleFileFormat.Osis, Fixtures.OsisMilestones)]
    public async Task A_written_file_imports_as_the_same_Bible_as_the_source(BibleFileFormat format, string source)
    {
        await using TempLibrary library = await TempLibrary.CreateAsync();
        IEnumerable<BibleVerse> Verses() => BibleFileReader.Read(new MemoryStream(Fixtures.Bytes(source)), format);
        await library.Db.Bibles.ImportVersesAsync(Bible with { TranslationId = "DIRECT" }, Verses());
        using var xml = new MemoryStream(Write(Verses()));
        Bible imported = await library.Db.Bibles.ImportZefaniaAsync(xml, "WRITTEN");

        Assert.Equal((Bible.Name, Bible.Language, Bible.LicenceNote), (imported.Name, imported.Language, imported.LicenceNote));
        Assert.Equal(await library.Db.Bibles.CountVersesAsync("DIRECT"), await library.Db.Bibles.CountVersesAsync("WRITTEN"));
        foreach (int book in Verses().Select(v => v.Book).Distinct())
        {
            var all = new BibleReference(book, 1, 1, 200, BibleReference.EndOfChapter);
            Assert.Equal(
                (await library.Db.Bibles.GetPassageAsync("DIRECT", all))!.Verses,
                (await library.Db.Bibles.GetPassageAsync("WRITTEN", all))!.Verses);
        }
    }

    [Fact]
    public void The_order_of_the_verses_does_not_change_the_file()
    {
        BibleVerse[] verses = [new(1, 1, 1, "one"), new(1, 1, 2, "two"), new(1, 2, 1, "three"), new(43, 3, 16, "four")];
        Assert.Equal(Write(verses), Write(verses.Reverse()));
    }

    [Fact]
    public void Without_verses_there_is_no_file() => Assert.Throws<InvalidDataException>(() => Write([new BibleVerse(67, 1, 1, "not one of the 66")]));
}
