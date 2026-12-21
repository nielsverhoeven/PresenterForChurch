// SPDX-License-Identifier: GPL-3.0-only
using System.Xml;
using Pfc.Domain;

namespace Pfc.Bibles.Tests;

public class ReaderTests
{
    private static List<BibleVerse> Read(string xml, BibleFileFormat format) =>
        [.. BibleFileReader.Read(new MemoryStream(Fixtures.Bytes(xml)), format)];

    [Fact]
    public void Usfx_KeepsScriptureAndDropsNotesHeadingsAndOtherBooks()
    {
        List<BibleVerse> v = Read(Fixtures.Usfx, BibleFileFormat.Usfx);
        Assert.Equal(
        [
            new BibleVerse(1, 1, 1, "alpha one, with a note."),
            new BibleVerse(1, 1, 2, "alpha two added text"),
            new BibleVerse(1, 1, 3, "line one of a range line two"),
            new BibleVerse(1, 2, 1, "beta one"),
            new BibleVerse(1, 2, 2, "beta two, stray spaces. But not .... here, nor .5 here"),
            new BibleVerse(1, 3, 1, "delta’s one"),
            new BibleVerse(1, 3, 2, "delta two"),
            new BibleVerse(1, 3, 3, "a verse inside a title"),
            new BibleVerse(43, 3, 16, "gamma sixteen"),
            new BibleVerse(43, 3, 17, "gamma seventeen"),
        ], v);
    }

    [Fact]
    public void Osis_ReadsVerseContainers()
    {
        List<BibleVerse> v = Read(Fixtures.OsisContainers, BibleFileFormat.Osis);
        Assert.Equal(
        [
            new BibleVerse(1, 1, 1, "alpha one"),
            new BibleVerse(1, 1, 2, "alpha two, with punctuation"),
            new BibleVerse(1, 1, 3, "a range"),
            new BibleVerse(43, 3, 16, "gamma sixteen"),
        ], v);
    }

    [Fact]
    public void Osis_ReadsVerseMilestonesAcrossLines()
    {
        List<BibleVerse> v = Read(Fixtures.OsisMilestones, BibleFileFormat.Osis);
        Assert.Equal(
        [
            new BibleVerse(19, 1, 1, "first line, second LORD line."),
            new BibleVerse(19, 1, 2, "part one"),
            new BibleVerse(19, 1, 2, "part two"),
            new BibleVerse(66, 22, 21, "the last verse"),
        ], v);
    }

    [Fact]
    public void BrokenXmlThrowsAndZefaniaIsNotReadHere()
    {
        Assert.Throws<XmlException>(() => Read("<usfx><book id=\"GEN\"><c id=\"1\"/><v id=\"1\"/>text", BibleFileFormat.Usfx));
        Assert.Throws<ArgumentOutOfRangeException>(() => Read(Fixtures.Zefania, BibleFileFormat.Zefania));
    }

    [Fact]
    public void ExternalEntitiesAreRefused()
    {
        const string xml = """
            <?xml version="1.0"?>
            <!DOCTYPE usfx [<!ENTITY ext SYSTEM "file:///etc/hostname">]>
            <usfx><book id="GEN"><c id="1"/><v id="1"/>safe &ext; text<ve/></book></usfx>
            """;
        Assert.Throws<XmlException>(() => Read(xml, BibleFileFormat.Usfx));
    }

    [Theory]
    [InlineData("Gen", 1)]
    [InlineData("GEN", 1)]
    [InlineData("Ps", 19)]
    [InlineData("PSA", 19)]
    [InlineData("1Thess", 52)]
    [InlineData("1TH", 52)]
    [InlineData("Phlm", 57)]
    [InlineData("Rev", 66)]
    [InlineData("REV", 66)]
    [InlineData("Tob", 0)]
    [InlineData("FRT", 0)]
    [InlineData(null, 0)]
    public void BookCodesMapToPfcBookNumbers(string? code, int book) => Assert.Equal(book, BookCodes.Find(code));
}
