// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Text;
using System.Text.Json;
using Pfc.Bibles;
using Pfc.Bibles.Fixtures;
using Pfc.Central.Contracts;
using Pfc.Central.Persistence;
using Pfc.Central.Services;
using Pfc.Domain;
using Pfc.Storage;
using Pfc.Sync;

namespace Pfc.Central.Tests;

/// <summary>Downloading translations of the catalogue into the central library; a fake web server gives invented text.</summary>
public sealed class BibleDownloadTests
{
    private const string Actor = CentralFactory.AdminEmail;

    private const string Usfx = """
        <usfx><book id="JHN"><c id="3"/><p><v id="16"/>gamma sixteen<ve/><v id="17"/>gamma &amp; seventeen<ve/></p></book></usfx>
        """;

    private const string Zefania = """
        <XMLBIBLE biblename="In the file"><BIBLEBOOK bnumber="1"><CHAPTER cnumber="1"><VERS vnumber="1">alpha one</VERS></CHAPTER></BIBLEBOOK></XMLBIBLE>
        """;

    private static BibleCatalog Catalog(params (string Id, string Format, string Body)[] files) => BibleCatalog.Parse(new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = 1,
        source = new { name = "Synthetic", url = "https://example.org", revision = "0", licencesCheckedOn = "2026-12-29" },
        translations = files.Select(f => new
        {
            id = f.Id,
            name = "Synthetic " + f.Id,
            language = "pt-BR",
            languageName = "Test",
            scope = "Bible",
            licence = "CC BY 4.0",
            licenceUrl = "https://creativecommons.org/licenses/by/4.0/",
            attribution = "© Nobody",
            format = f.Format,
            url = Url(f.Id),
            bytes = Encoding.UTF8.GetByteCount(f.Body),
            sha256 = CentralFactory.HashOf(Encoding.UTF8.GetBytes(f.Body)),
        }),
    })));

    private static string Url(string id) => "https://raw.githubusercontent.com/example/synthetic/0/" + id + ".xml";

    private static BibleDownloadService Service(CentralFactory server, FakeWeb web, params (string Id, string Format, string Body)[] files)
    {
        BibleDownloadService service = server.Get<BibleDownloadService>();
        service.Catalog = Catalog(files);
        service.HttpFactory = () => new HttpClient(web, disposeHandler: false);
        return service;
    }

    private static string[] LeftOver(CentralFactory server) => Directory.GetFiles(Path.Combine(server.DataDirectory, "blobs"), "*", SearchOption.AllDirectories);

    [Fact]
    public async Task A_downloaded_translation_reaches_a_computer_through_the_sync()
    {
        await using var server = new CentralFactory();
        using var web = new FakeWeb(new() { [Url("INV")] = Usfx, [Url("ZEF")] = Zefania });
        BibleDownloadService downloads = Service(server, web, ("INV", "usfx", Usfx), ("ZEF", "zefania", Zefania));

        LibraryEntry item = await downloads.InstallAsync(downloads.Catalog.Find("INV")!, Actor);
        await downloads.InstallAsync(downloads.Catalog.Find("ZEF")!, Actor);

        BiblePayload bible = item.Payload<BiblePayload>()!;
        Assert.Equal(("INV", "Synthetic INV", "pt", 2, BiblePayload.ZefaniaXml), (bible.TranslationId, bible.Name, bible.Language, bible.VerseCount, bible.Format));
        Assert.Contains("© Nobody", bible.LicenceNote, StringComparison.Ordinal);
        Assert.Equal(Actor, item.UpdatedBy);
        Assert.Equal("gamma & seventeen", Assert.Single(await server.Get<Services.BibleFileReader>().ReadPassageAsync(item.BlobHash!, BibleReference.Parse("John 3:17"))).Text);
        Assert.All(await downloads.GetStatusAsync(), s => Assert.NotNull(s.Installed));
        Assert.Equal(2, LeftOver(server).Length);

        string folder = Path.Combine(Path.GetTempPath(), "pfc-bible-sync", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        using (LibraryDatabase library = await LibraryDatabase.OpenAsync(Path.Combine(folder, "library.db")))
        {
            var engine = new SyncEngine(library, (url, token) => new CentralClient(server.CreateClient(), url, token));
            NewEnrolmentCode code = await server.Get<DeviceService>().CreateEnrolmentCodeAsync(false, Actor);
            await engine.ConnectAsync("http://localhost", code.Code, "Test computer");
            await engine.SyncAsync();
            BiblePassage passage = (await library.Bibles.GetPassageAsync("INV", BibleReference.Parse("John 3:16-17")))!;
            Assert.Equal(["gamma sixteen", "gamma & seventeen"], passage.Verses.Select(v => v.Text));
            Assert.Equal(bible.LicenceNote, passage.Bible.LicenceNote);
            Assert.Equal("Synthetic ZEF", (await library.Bibles.GetAsync("ZEF"))!.Name);
        }
    }

    [Fact]
    public async Task A_Bible_that_is_there_stays_as_it_is_and_nothing_is_fetched()
    {
        await using var server = new CentralFactory();
        using var web = new FakeWeb([]);
        BibleDownloadService downloads = Service(server, web, ("INV", "usfx", Usfx));
        string blob = await server.StoreBlobAsync(Encoding.UTF8.GetBytes(Zefania), "application/xml");
        await server.Get<LibraryStore>().UpsertAsync(ItemKinds.Bible, null, new BiblePayload("inv", "Our own", "en", null, 1), blob, "someone");

        Assert.Equal("Our own", (await downloads.InstallAsync(downloads.Catalog.Find("INV")!, Actor)).Name);
        Assert.Equal(0, web.Requests);
    }

    [Theory]
    [InlineData("other", "does not match")]
    [InlineData(null, "answered 404")]
    [InlineData("unreachable", "Check that the server itself has access to the internet")]
    public async Task A_failed_download_says_why_and_leaves_nothing_behind(string? answer, string expected)
    {
        await using var server = new CentralFactory();
        using var web = new FakeWeb(answer is null ? [] : new() { [Url("INV")] = answer });
        BibleDownloadService downloads = Service(server, web, ("INV", "usfx", Usfx));

        CentralException ex = await Assert.ThrowsAsync<CentralException>(() => downloads.InstallAsync(downloads.Catalog.Find("INV")!, Actor));
        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
        Assert.Empty(LeftOver(server));
        Assert.Null(Assert.Single(await downloads.GetStatusAsync()).Installed);
    }

    [Fact]
    public async Task A_disk_that_cannot_be_written_is_not_reported_as_a_missing_connection()
    {
        await using var server = new CentralFactory();
        using var web = new FakeWeb(new() { [Url("INV")] = Usfx });
        BibleDownloadService downloads = Service(server, web, ("INV", "usfx", Usfx));
        await downloads.GetStatusAsync();
        string temp = Path.Combine(server.DataDirectory, "blobs", "tmp");
        if (Directory.Exists(temp))
        {
            Directory.Delete(temp, recursive: true);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
        await File.WriteAllTextAsync(temp, "in the way");
        CentralException ex = await Assert.ThrowsAsync<CentralException>(() => downloads.InstallAsync(downloads.Catalog.Find("INV")!, Actor));
        Assert.Contains("could not be stored", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_people_who_download_the_same_translation_get_one_Bible()
    {
        await using var server = new CentralFactory();
        using var web = new FakeWeb(new() { [Url("INV")] = Usfx });
        BibleDownloadService downloads = Service(server, web, ("INV", "usfx", Usfx));
        LibraryEntry[] both = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => downloads.InstallAsync(downloads.Catalog.Find("INV")!, Actor)));
        Assert.Equal(both[0].Id, both[1].Id);
        Assert.Single(LeftOver(server));
    }

    [Fact]
    public async Task A_file_that_holds_no_verses_is_refused()
    {
        const string empty = "<usfx><book id=\"JHN\"/></usfx>";
        await using var server = new CentralFactory();
        using var web = new FakeWeb(new() { [Url("INV")] = empty });
        BibleDownloadService downloads = Service(server, web, ("INV", "usfx", empty));
        await Assert.ThrowsAsync<CentralException>(() => downloads.InstallAsync(downloads.Catalog.Find("INV")!, Actor));
        Assert.Empty(LeftOver(server));
    }

    [Fact]
    public async Task The_page_is_for_people_who_may_change_the_library()
    {
        await using var server = new CentralFactory();
        await server.Get<UserService>().CreateAsync("viewer@example.org", "Viewer", "long-enough-password", UserRoles.Viewer, "test");
        HttpClient admin = server.Browser();
        using HttpResponseMessage a = await CentralFactory.SignInAsync(admin);
        Assert.Contains("href=\"/bibles/download\"", await admin.GetStringAsync("/bibles"), StringComparison.Ordinal);
        Assert.Contains("Statenvertaling", await admin.GetStringAsync("/bibles/download"), StringComparison.Ordinal);

        HttpClient viewer = server.Browser();
        using HttpResponseMessage v = await CentralFactory.SignInAsync(viewer, "viewer@example.org", "long-enough-password");
        Assert.DoesNotContain("href=\"/bibles/download\"", await viewer.GetStringAsync("/bibles"), StringComparison.Ordinal);
        using HttpResponseMessage refused = await viewer.GetAsync("/bibles/download");
        Assert.NotEqual(HttpStatusCode.OK, refused.StatusCode);
    }

    [Fact]
    public async Task The_live_list_is_fetched_once_and_its_translations_are_stored()
    {
        await using var server = new CentralFactory();
        using var web = new EbibleFixture();
        BibleDownloadService downloads = server.Get<BibleDownloadService>();
        downloads.HttpFactory = web.Client;
        web.Fail(EbibleCatalog.ListUrl.AbsoluteUri, null);
        CentralException ex = await Assert.ThrowsAsync<CentralException>(() => downloads.EbibleAsync());
        Assert.Contains("could not reach ebible.org", ex.Message, StringComparison.Ordinal);

        web.List(EbibleFixture.Row("nld", "nldtst", "Nederlands", "Verzonnen tekst", "Dutch", "Copyright © Nobody", "Creative Commons Attribution Share Alike", 0, 27),
            EbibleFixture.Row("nld", "nldwrong", "Nederlands", "T", "T", "Copyright © Nobody", "Creative Commons Attribution", 0, 27));
        web.Archive("nldwrong", EbibleFixture.ShareAlike);
        BibleCatalog list = await downloads.EbibleAsync();
        Assert.Same(list, await downloads.EbibleAsync());
        Assert.Equal(2, web.Requests.Count);

        // A list that cannot be refreshed stays in use, and the next try waits a while.
        server.Clock.Advance(TimeSpan.FromHours(13));
        web.Fail(EbibleCatalog.ListUrl.AbsoluteUri, null);
        Assert.Same(list, await downloads.EbibleAsync());
        Assert.Same(list, await downloads.EbibleAsync());
        Assert.Equal(3, web.Requests.Count);

        BiblePayload bible = (await downloads.InstallAsync(list.Find("NLDTST")!, Actor)).Payload<BiblePayload>()!;
        Assert.Equal(("NLDTST", "Verzonnen tekst", "nl", 2), (bible.TranslationId, bible.Name, bible.Language, bible.VerseCount));
        Assert.Contains("© Nobody", bible.LicenceNote, StringComparison.Ordinal);
        ex = await Assert.ThrowsAsync<CentralException>(() => downloads.InstallAsync(list.Find("NLDWRONG")!, Actor));
        Assert.Contains("does not state the licence", ex.Message, StringComparison.Ordinal);
        Assert.Equal([true, false], (await downloads.GetStatusAsync(list)).OrderBy(s => s.Entry.Id).Select(s => s.Installed is not null));
        Assert.Single(LeftOver(server));
    }

    private sealed class FakeWeb(Dictionary<string, string> files) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            string? body = files.GetValueOrDefault(request.RequestUri!.AbsoluteUri);
            return body == "unreachable"
                ? throw new HttpRequestException("No route to host")
                : Task.FromResult(new HttpResponseMessage(body is null ? HttpStatusCode.NotFound : HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new StringContent(body ?? string.Empty),
                });
        }
    }
}
