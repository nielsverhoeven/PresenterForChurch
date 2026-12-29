// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using Pfc.Bibles.Fixtures;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Bibles.Tests;

/// <summary>The live list of eBible.org and its archives, on invented rows and text.</summary>
public class EbibleTests
{
    private const string Cc = "Creative Commons Attribution Share Alike";
    private const string ListUrl = "https://ebible.org/Scriptures/translations.csv";

    private static readonly string[] RefusedLicences =
    [
        "Creative Commons Attribution Non-Commercial No Derivatives", "Creative Commons Attribution No Derivatives",
        "Creative Commons Attribution Non-Commercial", "WBT Verbatim", "Other License", "All Rights Reserved", "", "public domain?",
    ];

    private static BibleCatalog Parse(params string[] rows) => EbibleCatalog.Parse(new MemoryStream(EbibleFixture.Csv(rows)));

    [Fact]
    public void The_list_becomes_entries_with_licence_attribution_language_and_scope()
    {
        BibleCatalog catalog = Parse(
            EbibleFixture.Row("zzz", "zzz", "Zedlandic", "Text, with \"quotes\"\nand a break", "", "public domain", "Public Domain", 0, 3),
            EbibleFixture.Row("deu", "deu1", "German, Standard", "Ein Text", "German Text", "Copyright © 2020 Nobody", "Creative Commons Attribution", 39, 27),
            EbibleFixture.Row("nld", "nld-t_1", "Nederlands", "\u200eEen tekst", "Dutch Text", "Copyright © Nobody", Cc, 38, 27, dc: 8));

        Assert.Equal(["NLDT1", "DEU1", "ZZZ"], catalog.Translations.Select(e => e.Id));
        BibleCatalogEntry dutch = catalog.Translations[0];
        Assert.Equal(("Een tekst", "Dutch Text", "nl", "Dutch", "Bible"), (dutch.Name, dutch.Note, dutch.Language, dutch.LanguageName, dutch.Scope));
        Assert.Equal("CC BY-SA 4.0. Copyright © Nobody. https://creativecommons.org/licenses/by-sa/4.0/", dutch.LicenceNote);
        Assert.Equal("https://ebible.org/Scriptures/nld-t_1_usfx.zip", dutch.Url.AbsoluteUri);
        Assert.Equal(("CC BY 4.0", "German"), (catalog.Translations[1].Licence, catalog.Translations[1].LanguageName));
        BibleCatalogEntry last = catalog.Translations[2];
        Assert.Equal(("Text, with \"quotes\" and a break", null, "zzz", "Part of the Bible", "Public domain"), (last.Name, last.Note, last.Language, last.Scope, last.LicenceNote));
        Assert.All(catalog.Translations, e => Assert.True(BibleCatalog.IsAcceptedLicence(e.Licence)));
    }

    [Fact]
    public void Only_what_may_be_used_freely_gets_through()
    {
        string good = EbibleFixture.Row("eng", "enggood", "English", "Good", "Good", "public domain", "Public Domain", 39, 27);
        string[] bad =
        [
            .. RefusedLicences.Select((l, i) => EbibleFixture.Row("eng", "engl" + i, "English", "T", "T", "Copyright Nobody", l, 39, 27)),
            EbibleFixture.Row("eng", "engclosed", "English", "T", "T", "public domain", "Public Domain", 39, 27, redistributable: false),
            EbibleFixture.Row("eng", "engnofile", "English", "T", "T", "public domain", "Public Domain", 39, 27, downloadable: false),
            EbibleFixture.Row("eng", "engnoattribution", "English", "T", "T", "", Cc, 39, 27),
            EbibleFixture.Row("eng", "engempty", "English", "T", "T", "public domain", "Public Domain", 0, 0),
            EbibleFixture.Row("eng", "../eng", "English", "T", "T", "public domain", "Public Domain", 39, 27),
            EbibleFixture.Row("eng", "engBBE", "English", "T", "T", "public domain", "Public Domain", 39, 27),
            EbibleFixture.Row("ron", "ron1924", "Romanian", "T", "T", "public domain", "Public Domain", 39, 27),
            EbibleFixture.Row("hrv", "hrv", "Croatian", "T", "T", "public domain", "Public Domain", 39, 27),
            "\"eng\",\"engshort\"\r\n",
        ];
        Assert.Equal("ENGGOOD", Assert.Single(Parse([good, .. bad]).Translations).Id);
        Assert.Throws<FormatException>(() => Parse(bad));
        Assert.Throws<FormatException>(() => EbibleCatalog.Parse(new MemoryStream("<html>Sorry</html>"u8.ToArray())));
        Assert.Throws<FormatException>(() => EbibleCatalog.Parse(new MemoryStream()));
    }

    [Fact]
    public void An_id_of_the_built_in_catalogue_is_not_taken_for_the_same_translation() =>
        Assert.Equal("KJVEB", Assert.Single(Parse(EbibleFixture.Row("eng", "kjv", "English", "T", "T", "public domain", "Public Domain", 39, 27)).Translations).Id);

    [Fact]
    public async Task A_translation_is_unpacked_checked_and_stored()
    {
        await using TempLibrary library = await TempLibrary.CreateAsync();
        using var server = new EbibleFixture();
        using HttpClient http = server.Client();
        BibleCatalog catalog = await EbibleCatalog.FetchAsync(http);
        Assert.Equal(["NLDTST", "ZZZTST"], catalog.Translations.Select(e => e.Id));

        string temp = Directory.CreateTempSubdirectory("pfc-eb").FullName;
        var downloader = new BibleDownloader(library.Db.Bibles, http) { TempDirectory = temp };
        IReadOnlyList<BibleInstallResult> results = await downloader.InstallManyAsync(catalog.Translations);
        Assert.All(results, r => Assert.True(r.Succeeded, r.Error));
        BiblePassage passage = (await library.Db.Bibles.GetPassageAsync("NLDTST", BibleReference.Parse("John 3:17")))!;
        Assert.Equal("gamma seventeen", passage.Verses.Single().Text);
        Assert.Equal(("nl", "Verzonnen tekst"), (passage.Bible.Language, passage.Bible.Name));
        Assert.Contains("© 2026 Nobody, Inc.", passage.Bible.LicenceNote, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(temp));
        Directory.Delete(temp);
    }

    [Theory]
    [InlineData("<a href='http://creativecommons.org/licenses/by-nc-nd/4.0/'>", null, BibleDownloadError.Licence)]
    [InlineData("<a href='http://creativecommons.org/licenses/by/4.0/'>", null, BibleDownloadError.Licence)]
    [InlineData("<a href='http://creativecommons.org/licenses/by-sa/3.0/'>", null, BibleDownloadError.Licence)]
    [InlineData(EbibleFixture.ShareAlike + "<a href='http://creativecommons.org/licenses/by-nc/4.0/'>", null, BibleDownloadError.Licence)]
    [InlineData(EbibleFixture.PublicDomain, null, BibleDownloadError.Licence)]
    [InlineData(EbibleFixture.ShareAlike, "0000000000000000000000000000000000000000000000000000000000000000", BibleDownloadError.Mismatch)]
    [InlineData(EbibleFixture.ShareAlike, "none", BibleDownloadError.Conversion)]
    public async Task An_archive_that_does_not_agree_is_refused(string statement, string? checksum, BibleDownloadError expected)
    {
        using var server = new EbibleFixture();
        server.Archive("nldtst", statement, checksum);
        await Refused(server, expected);
    }

    [Theory]
    [InlineData("<b>Public Domain</b> You need permission to print it in the United Kingdom.", true)]
    [InlineData("(c) 2020 X. All rights <i>reserved</i>. This text is not in the Public Domain.", false)]
    [InlineData("Public Domain in the United States only. Non-commercial use only.", false)]
    [InlineData("Free to use", false)]
    public void A_public_domain_statement_must_not_contradict_itself(string statement, bool accepted) =>
        Assert.Equal(accepted, EbibleArchive.HasLicence(Parse(EbibleFixture.Row("eng", "eng1", "English", "T", "T", "public domain", "Public Domain", 39, 27)).Translations[0], statement));

    [Fact]
    public void The_King_James_Version_says_that_it_is_not_free_in_the_United_Kingdom() =>
        Assert.Contains("United Kingdom", Parse(EbibleFixture.Row("eng", "eng-kjv", "English", "KJV", "King James", "public domain", "Public Domain", 39, 27)).Translations[0].Note, StringComparison.Ordinal);

    [Fact]
    public async Task Something_that_is_not_an_archive_with_one_text_is_refused()
    {
        using var server = new EbibleFixture();
        const string url = "https://ebible.org/Scriptures/nldtst_usfx.zip";
        await Refused(server.Serve(url, "<html>Sorry</html>"u8.ToArray()), BibleDownloadError.Conversion);
        await Refused(server.Serve(url, EbibleFixture.Zip("nldtst", EbibleFixture.ShareAlike)[..200]), BibleDownloadError.Conversion);
        await Refused(server.Serve(url, EbibleFixture.Zip("nldtst", EbibleFixture.ShareAlike, "<usfx>")), BibleDownloadError.Conversion);
        await Refused(server.Serve(url, EbibleFixture.Zip("nldtst", EbibleFixture.ShareAlike, "<usfx/>")), BibleDownloadError.Conversion);
    }

    private static async Task Refused(EbibleFixture server, BibleDownloadError expected)
    {
        await using TempLibrary library = await TempLibrary.CreateAsync();
        using HttpClient http = server.Client();
        BibleCatalogEntry entry = (await EbibleCatalog.FetchAsync(http)).Find("NLDTST")!;
        BibleDownloadException ex = await Assert.ThrowsAsync<BibleDownloadException>(() => new BibleDownloader(library.Db.Bibles, http).InstallAsync(entry));
        Assert.Equal(expected, ex.Error);
        Assert.Empty(await library.Db.Bibles.ListAsync());
    }

    [Fact]
    public async Task A_list_that_cannot_be_fetched_says_why()
    {
        using var server = new EbibleFixture();
        using HttpClient http = server.Client();
        async Task<BibleDownloadError> Error() => (await Assert.ThrowsAsync<BibleDownloadException>(() => EbibleCatalog.FetchAsync(http))).Error;
        server.Fail(ListUrl, HttpStatusCode.ServiceUnavailable);
        Assert.Equal(BibleDownloadError.ServerStatus, await Error());
        server.Fail(ListUrl, null);
        Assert.Equal(BibleDownloadError.Network, await Error());
        server.Serve(ListUrl, new byte[EbibleCatalog.MaxListBytes + 1]);
        Assert.Equal(BibleDownloadError.TooLarge, await Error());
        server.Serve(ListUrl, "nothing"u8.ToArray());
        Assert.Equal(BibleDownloadError.Conversion, await Error());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => EbibleCatalog.FetchAsync(http, new CancellationToken(canceled: true)));
    }

    [Fact]
    public void Daniel_in_the_Greek_form_counts_only_when_no_other_Daniel_came_before_it()
    {
        static string Book(string code, string text) => $"<book id=\"{code}\"><c id=\"1\"/><p><v id=\"1\"/>{text}<ve/></p></book>";
        static string[] Read(params string[] books) =>
            [.. BibleFileReader.ReadUsfx(new MemoryStream(Fixtures.Bytes("<usfx>" + string.Concat(books) + "</usfx>"))).Select(v => v.Book + " " + v.Text)];
        Assert.Equal(["27 greek"], Read(Book("DAG", "greek")));
        Assert.Equal(["27 own", "17 greek"], Read(Book("DAN", "own"), Book("DAG", "greek"), Book("ESG", "greek")));
        Assert.Equal(["27 greek"], Read(Book("DAG", "greek"), Book("DAN", "own")));
        Assert.Equal(["19 one", "19 two"], Read(Book("PSA", "one"), Book("PSA", "two")));
    }

    [Fact]
    public async Task The_console_tool_reads_the_live_list()
    {
        await using TempLibrary library = await TempLibrary.CreateAsync();
        using var server = new EbibleFixture();
        using HttpClient http = server.Client();
        async Task<(int, string)> Run(params string[] args)
        {
            using var output = new StringWriter();
            return (await BiblesCli.RunAsync(args, output, output, http), output.ToString());
        }

        (int code, string text) = await Run("list", "--source", "ebible", "--language", "nl");
        Assert.Equal(0, code);
        Assert.Contains("NLDTST", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ZZZTST", text, StringComparison.Ordinal);
        Assert.Equal(2, (await Run("list", "--source", "other")).Item1);

        string file = Path.Combine(Directory.CreateTempSubdirectory("pfc-eb").FullName, "library.db");
        Assert.Equal(2, (await Run("install", "--all", "--source", "ebible", "--library", file)).Item1);
        Assert.Equal(0, (await Run("install", "NLDTST", "--source", "ebible", "--library", file)).Item1);
        server.Fail(ListUrl, null);
        Assert.Equal(1, (await Run("list", "--source", "ebible")).Item1);
    }
}
