// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Pfc.Bibles.Fixtures;

/// <summary>A small list and archives in the form of eBible.org, with invented text, and a server that gives them.</summary>
internal sealed class EbibleFixture : HttpMessageHandler
{
    public const string ShareAlike = "<p><a href='http://creativecommons.org/licenses/by-sa/4.0/'>Creative Commons Attribution Share-Alike license 4.0.</a></p>";

    public const string PublicDomain = "<p><a href='http://en.wikipedia.org/wiki/Public_domain'>Public Domain</a></p>";

    public const string Text = """
        <?xml version="1.0" encoding="utf-8"?><usfx><book id="JHN"><c id="3"/><p><v id="16"/>gamma sixteen<ve/><v id="17"/>gamma seventeen<ve/></p></book></usfx>
        """;

    private const string Header = "\"languageCode\",\"translationId\",\"languageName\",\"languageNameInEnglish\",\"title\",\"shortTitle\",\"Redistributable\","
        + "\"Copyright\",\"OTbooks\",\"NTbooks\",\"DCbooks\",\"downloadable\",\"license\"\r\n";

    private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new(StringComparer.Ordinal);

    /// <summary>Two usable translations (NLDTST, Dutch, CC BY-SA, and ZZZTST, public domain) and one that may not be used.</summary>
    public EbibleFixture()
    {
        List(Row("zzz", "zzztst", "Zedlandic", "Zedland Text", "Zedland Text", "public domain", "Public Domain", 39, 27),
            Row("nld", "nldtst", "Nederlands", "Verzonnen tekst", "Dutch Invented Text", "Copyright © 2026 Nobody, Inc.", "Creative Commons Attribution Share Alike", 0, 27),
            Row("eng", "engno", "English", "Not free", "Not free", "Copyright © Nobody", "Creative Commons Attribution Non-Commercial No Derivatives", 39, 27));
        Archive("nldtst", ShareAlike);
        Archive("zzztst", PublicDomain);
    }

    /// <summary>The addresses that were asked for.</summary>
    public List<string> Requests { get; } = [];

    /// <summary>One line of the list.</summary>
    public static string Row(string code, string id, string language, string title, string shortTitle, string copyright, string licence, int ot, int nt, int dc = 0,
        bool redistributable = true, bool downloadable = true) =>
        string.Join(',', new object[] { code, id, language, language, title, shortTitle, redistributable, copyright, ot, nt, dc, downloadable, licence }
            .Select(f => "\"" + f.ToString()!.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"")) + "\r\n";

    /// <summary>The list as the site gives it: with a byte order mark.</summary>
    public static byte[] Csv(params string[] rows) => [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(Header + string.Concat(rows))];

    /// <summary>An archive with the text, the licence statement and the checksum file.</summary>
    public static byte[] Zip(string id, string statement, string text = Text, string? checksum = null)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string content)
            {
                using Stream s = zip.CreateEntry(name).Open();
                s.Write(Encoding.UTF8.GetBytes(content));
            }

            Add("BookNames.xml", "<BookNames/>");
            Add(id + "_usfx.xml", text);
            Add("copr.htm", "<html>" + statement + "</html>");
            Add("signature.txt.asc", "-----BEGIN PGP SIGNED MESSAGE-----\n# a remark\n"
                + (checksum ?? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))) + "  " + id + "_usfx.xml\n");
        }

        return bytes.ToArray();
    }

    public EbibleFixture List(params string[] rows) => Serve("https://ebible.org/Scriptures/translations.csv", Csv(rows));

    public EbibleFixture Archive(string id, string statement, string? checksum = null) =>
        Serve($"https://ebible.org/Scriptures/{id}_usfx.zip", Zip(id, statement, checksum: checksum));

    public EbibleFixture Serve(string url, byte[] body)
    {
        _routes[url] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        return this;
    }

    /// <summary>Makes an address give an error (null: no connection).</summary>
    public EbibleFixture Fail(string url, HttpStatusCode? status)
    {
        _routes[url] = () => status is { } s ? new HttpResponseMessage(s) : throw new HttpRequestException("No route to host");
        return this;
    }

    public HttpClient Client() => new(this, disposeHandler: false);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string url = request.RequestUri!.AbsoluteUri;
        lock (Requests)
        {
            Requests.Add(url);
        }

        HttpResponseMessage response = _routes.TryGetValue(url, out Func<HttpResponseMessage>? make) ? make() : new HttpResponseMessage(HttpStatusCode.NotFound);
        response.RequestMessage = request;
        return Task.FromResult(response);
    }
}
