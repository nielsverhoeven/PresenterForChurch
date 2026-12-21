// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using Pfc.Central.Contracts;
using Pfc.Central.Services;
using Pfc.Domain;

namespace Pfc.Central.Tests;

public sealed class BibleFileReaderTests
{
    // Invented placeholder text, no Bible text.
    private const string Invented = """
        <?xml version="1.0" encoding="utf-8"?>
        <XMLBIBLE biblename="Placeholder">
          <INFORMATION><title>Invented Test Translation</title><language>ENG</language><rights>No rights: invented</rights></INFORMATION>
          <BIBLEBOOK bnumber="43">
            <CHAPTER cnumber="3">
              <VERS vnumber="15">Verse text 15</VERS>
              <VERS vnumber="16">Verse   text <NOTE>a note</NOTE><STYLE>16</STYLE></VERS>
              <VERS vnumber="17">Verse text 17</VERS>
            </CHAPTER>
            <CHAPTER cnumber="4"><VERS vnumber="1">Verse text 4:1</VERS></CHAPTER>
          </BIBLEBOOK>
        </XMLBIBLE>
        """;

    private static MemoryStream Stream(string xml) => new(Encoding.UTF8.GetBytes(xml));

    [Fact]
    public async Task Inspect_reads_the_header_and_counts_verses()
    {
        await using var server = new CentralFactory();
        BibleFileInfo info = await server.Get<BibleFileReader>().InspectAsync(Stream(Invented));
        Assert.Equal(new BibleFileInfo("Invented Test Translation", "en", "No rights: invented", 4), info);
    }

    private static string Bible(string verses) =>
        $"<XMLBIBLE><BIBLEBOOK bnumber=\"1\"><CHAPTER cnumber=\"1\">{verses}</CHAPTER></BIBLEBOOK></XMLBIBLE>";

    private static string Repeat(string part, int count) => new StringBuilder().Insert(0, part, count).ToString();

    [Fact]
    public async Task Deep_nesting_is_refused_quickly()
    {
        await using var server = new CentralFactory();
        BibleFileReader reader = server.Get<BibleFileReader>();
        string xml = Bible("<VERS vnumber=\"1\">" + Repeat("<a>", 40_000) + "x" + Repeat("</a>", 40_000) + "</VERS>");

        var watch = System.Diagnostics.Stopwatch.StartNew();
        CentralException refused = await Assert.ThrowsAsync<CentralException>(() => reader.InspectAsync(Stream(xml)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), watch.Elapsed.ToString());
        Assert.Equal(ErrorCodes.InvalidPayload, refused.Code);
        Assert.Contains("deep", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_verse_and_the_number_of_verses_are_limited()
    {
        await using var server = new CentralFactory();
        BibleFileReader reader = server.Get<BibleFileReader>();
        string longest = Bible($"<VERS vnumber=\"1\">{new string('x', BibleFileReader.MaxVerseLength)}</VERS>");
        Assert.Equal(1, (await reader.InspectAsync(Stream(longest))).VerseCount);

        foreach (string xml in new[]
        {
            Bible($"<VERS vnumber=\"1\">{new string('x', BibleFileReader.MaxVerseLength + 1)}</VERS>"),
            Bible($"<VERS vnumber=\"1\">{Repeat("<s>word</s>", 5_000)}</VERS>"),
            Bible(Repeat("<VERS/>", BibleFileReader.MaxVerses + 1) + "<VERS vnumber=\"1\">x</VERS>"),
        })
        {
            CentralException refused = await Assert.ThrowsAsync<CentralException>(() => reader.InspectAsync(Stream(xml)));
            Assert.Equal(ErrorCodes.InvalidPayload, refused.Code);
        }
    }

    [Fact]
    public async Task Reading_can_be_cancelled()
    {
        await using var server = new CentralFactory();
        BibleFileReader reader = server.Get<BibleFileReader>();
        string hash = await server.StoreBlobAsync(Encoding.UTF8.GetBytes(Invented), "application/xml");
        var cancelled = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.InspectAsync(Stream(Invented), cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadPassageAsync(hash, BibleReference.Parse("John 3"), cancelled));
    }

    [Fact]
    public async Task Passages_come_from_the_stored_file()
    {
        await using var server = new CentralFactory();
        BibleFileReader reader = server.Get<BibleFileReader>();
        string hash = await server.StoreBlobAsync(Encoding.UTF8.GetBytes(Invented), "application/xml");

        IReadOnlyList<BibleVerse> verses = await reader.ReadPassageAsync(hash, BibleReference.Parse("John 3:16-17"));
        Assert.Equal([new BibleVerse(43, 3, 16, "Verse text 16"), new BibleVerse(43, 3, 17, "Verse text 17")], verses);
        Assert.Equal(4, (await reader.ReadPassageAsync(hash, BibleReference.Parse("John 3-4"))).Count);
        Assert.Empty(await reader.ReadPassageAsync(hash, BibleReference.Parse("Ps 23")));
        CentralException missing = await Assert.ThrowsAsync<CentralException>(
            () => reader.ReadPassageAsync(CentralFactory.HashOf([1]), BibleReference.Parse("Ps 23")));
        Assert.Equal(ErrorCodes.BlobMissing, missing.Code);
    }

    [Theory]
    [InlineData("<XMLBIBLE></XMLBIBLE>")]
    [InlineData("not xml at all")]
    [InlineData("<XMLBIBLE><BIBLEBOOK bnumber=\"1\"><CHAPTER cnumber=\"1\"><VERS vnumber=\"1\">Verse text 1</VERS>")]
    [InlineData("<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/hostname\">]><XMLBIBLE><BIBLEBOOK bnumber=\"1\"><CHAPTER cnumber=\"1\"><VERS vnumber=\"1\">&e;</VERS></CHAPTER></BIBLEBOOK></XMLBIBLE>")]
    public async Task Unusable_files_are_refused(string xml)
    {
        await using var server = new CentralFactory();
        CentralException refused = await Assert.ThrowsAsync<CentralException>(() => server.Get<BibleFileReader>().InspectAsync(Stream(xml)));
        Assert.Equal(ErrorCodes.InvalidPayload, refused.Code);
    }
}
