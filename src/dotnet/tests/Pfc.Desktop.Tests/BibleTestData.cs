// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Pfc.Bibles;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Desktop.Tests;

/// <summary>Demo Bibles with invented text only, a demo catalogue and a fake download server for the Bible workspace tests.</summary>
internal static class BibleTestData
{
    /// <summary>Licence note of the demo translation under a Creative Commons licence.</summary>
    public const string CcNote = "CC BY-SA 4.0. Copyright Demo Translators. https://creativecommons.org/licenses/by-sa/4.0/";

    /// <summary>
    /// A small demo translation: Genesis (3 chapters of 10 verses), Psalms (2 chapters of 6), John (4 chapters of 20) and Jude
    /// (1 chapter of 25). Every verse is an invented sentence that names its place.
    /// </summary>
    public static Task<Bible> InstallDemoAsync(LibraryDatabase db, string id = "DEMO", string language = "en", string? licenceNote = "Synthetic test data") =>
        db.Bibles.ImportVersesAsync(new Bible(id, "Demo Translation " + id, language, licenceNote),
            Verses((1, 3, 10), (19, 2, 6), (43, 4, 20), (65, 1, 25)));

    /// <summary>A demo translation of the size of a full Bible: 66 books of 18 chapters of 26 verses (30,888 verses), invented text.</summary>
    public static Task<Bible> InstallFullSizeAsync(LibraryDatabase db, string id = "FULL") =>
        db.Bibles.ImportVersesAsync(new Bible(id, "Full-size Demo", "en", "Synthetic test data"),
            Verses([.. Enumerable.Range(1, BibleBooks.Count).Select(b => (b, 18, 26))]));

    private static IEnumerable<BibleVerse> Verses(params (int Book, int Chapters, int VersesPerChapter)[] books)
    {
        foreach ((int book, int chapters, int perChapter) in books)
        {
            for (int c = 1; c <= chapters; c++)
            {
                for (int v = 1; v <= perChapter; v++)
                {
                    yield return new BibleVerse(book, c, v, string.Create(CultureInfo.InvariantCulture, $"Invented sentence {book}.{c}.{v} of the demo text, long enough to fill a line."));
                }
            }
        }
    }

    /// <summary>A synthetic Zefania file with a few invented verses in Genesis and John.</summary>
    public static byte[] ZefaniaFile(string name) => Encoding.UTF8.GetBytes($"""
        <XMLBIBLE biblename="{name}"><INFORMATION><title>{name}</title><language>ENG</language></INFORMATION>
        <BIBLEBOOK bnumber="1"><CHAPTER cnumber="1"><VERS vnumber="1">invented one</VERS><VERS vnumber="2">invented two</VERS></CHAPTER></BIBLEBOOK>
        <BIBLEBOOK bnumber="43"><CHAPTER cnumber="3"><VERS vnumber="16">invented sixteen</VERS><VERS vnumber="17">invented seventeen</VERS></CHAPTER></BIBLEBOOK>
        </XMLBIBLE>
        """);

    /// <summary>
    /// A demo catalogue of four entries in three languages: ALPHA (Dutch, public domain, with a note), BETA (English, Creative
    /// Commons, with attribution), GAMMA (English, New Testament) and DELTA (German). Sizes and checksums match
    /// <see cref="ZefaniaFile"/> of the entry's id.
    /// </summary>
    public static BibleCatalog Catalog()
    {
        string Entry(string id, string language, string languageName, string scope, string licence, string? extra = null)
        {
            byte[] file = ZefaniaFile(id);
            return $$"""
                { "id": "{{id}}", "name": "Demo {{id}}", "language": "{{language}}", "languageName": "{{languageName}}", "scope": "{{scope}}",
                  "licence": "{{licence}}", {{extra}} "format": "Zefania", "url": "https://raw.githubusercontent.com/example/demo/0000/{{id}}.xml",
                  "bytes": {{file.Length}}, "sha256": "{{Convert.ToHexStringLower(SHA256.HashData(file))}}" }
                """;
        }

        string json = $$"""
            { "version": 1,
              "source": { "name": "Demo collection", "url": "https://example.org/demo", "revision": "0000", "licencesCheckedOn": "2026-12-21" },
              "translations": [
                {{Entry("ALPHA", "nl", "Dutch", "Bible", "Public domain", "\"note\": \"A note about the numbering of this demo file.\",")}},
                {{Entry("BETA", "en", "English", "Bible", "CC BY-SA 4.0", "\"licenceUrl\": \"https://creativecommons.org/licenses/by-sa/4.0/\", \"attribution\": \"Copyright Demo Translators\",")}},
                {{Entry("GAMMA", "en", "English", "New Testament", "Public domain")}},
                {{Entry("DELTA", "de", "German", "Part of the Bible", "Public domain")}}
              ] }
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return BibleCatalog.Parse(stream);
    }
}

/// <summary>Serves fixed bodies per URL; anything else is 404.</summary>
internal sealed class FakeBibleServer : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new(StringComparer.Ordinal);

    /// <summary>Number of requests received.</summary>
    public int Requests { get; private set; }

    /// <summary>Serves the synthetic file of every entry of the catalogue, except the ids in <paramref name="missing"/>.</summary>
    public static FakeBibleServer For(BibleCatalog catalog, params string[] missing)
    {
        var server = new FakeBibleServer();
        foreach (BibleCatalogEntry entry in catalog.Translations.Where(e => !missing.Contains(e.Id)))
        {
            byte[] body = BibleTestData.ZefaniaFile(entry.Id);
            server._routes[entry.Url.AbsoluteUri] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        }

        return server;
    }

    /// <summary>Lets the download of one entry hang until it is cancelled.</summary>
    public FakeBibleServer Hang(BibleCatalogEntry entry)
    {
        _routes[entry.Url.AbsoluteUri] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new NeverEndingStream()) };
        return this;
    }

    /// <summary>A client on this server.</summary>
    public HttpClient Client() => new(this, disposeHandler: false);

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests++;
        cancellationToken.ThrowIfCancellationRequested();
        HttpResponseMessage response = _routes.TryGetValue(request.RequestUri!.AbsoluteUri, out Func<HttpResponseMessage>? make)
            ? make()
            : new HttpResponseMessage(HttpStatusCode.NotFound);
        response.RequestMessage ??= request;
        return Task.FromResult(response);
    }

    /// <summary>A response body that never delivers data until the read is cancelled.</summary>
    private sealed class NeverEndingStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => 0; set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
