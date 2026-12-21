// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Pfc.Storage;

namespace Pfc.Bibles.Tests;

/// <summary>Synthetic Bible files (invented text only) and a fake HTTP server.</summary>
internal static class Fixtures
{
    public const string Usfx = """
        <?xml version="1.0" encoding="utf-8"?>
        <usfx><languageCode>eng</languageCode>
        <book id="FRT"><id id="FRT">Preface</id><p sfm="ip">front matter <v id="1"/>must be skipped<ve/></p></book>
        <book id="GEN"><id id="GEN">Synthetic</id><h>Genesis</h><toc level="1">Genesis</toc><p sfm="mt">Genesis</p>
        <c id="1"/>
        <s style="s1">A heading</s>
        <p sfm="r">(Reference line 1:1)</p>
        <p><v id="1" bcv="GEN.1.1"/><w s="H1">alpha</w> <w s="H2">one</w><f caller="+"><fr>1:1 </fr><ft>a footnote</ft></f>, with a note.
        <ve/>
        <v id="2"/>alpha two<x caller="-"><xo>1:2 </xo><xt>Exod 1:1</xt></x> <add>added</add> text <rq>Exod 1:2</rq><ve/></p>
        <q style="q1"><v id="3-4"/>line one of a range</q>
        <q style="q2">line two<ve/></q>
        <c id="2"/>
        <d>A descriptive title.</d>
        <p><v id="1"/>beta one
        <s>Heading inside an open verse</s>
        <v id="2"/>beta <w s="H1">two</w> , stray <add>spaces</add> . But not .... here, nor .5 here</p>
        <c id="3"/>
        <p><v id="1"/>delta&#146;s one
        <d>LETTER<ve/></d>
        <v id="2"/>delta two<ve/></p>
        <d><v id="3"/>a verse inside a title<ve/></d>
        </book>
        <book id="TOB"><c id="1"/><p><v id="1"/>another book that PfC does not store<ve/></p></book>
        <book id="JHN"><c id="3"/><p><v id="16"/><wj>gamma sixteen</wj><ve/><v id="17a"/>gamma seventeen<ve/></p></book>
        </usfx>
        """;

    public const string OsisContainers = """
        <?xml version='1.0' encoding='UTF-8'?>
        <osis xmlns='http://www.bibletechnologies.net/2003/OSIS/namespace'>
          <osisText osisIDWork='test' xml:lang='de'>
            <header><work osisWork='test'><title>Header title</title><rights>Synthetic test data</rights></work></header>
            <div type='book' osisID='Gen'>
              <title>Genesis</title>
              <chapter osisID='Gen.1'>
                <verse osisID='Gen.1.1'>alpha <note>a note</note>one</verse>
                <verse osisID='Gen.1.2'>alpha two <note type='x'>n</note>, with punctuation</verse>
                <verse osisID='Gen.1.3 Gen.1.4'>a &lt;b&gt;range&lt;/b&gt;</verse>
              </chapter>
            </div>
            <div type='book' osisID='Tob'><chapter osisID='Tob.1'><verse osisID='Tob.1.1'>not stored</verse></chapter></div>
            <div type='book' osisID='John'><chapter osisID='John.3'><verse osisID='John.3.16'>gamma sixteen</verse></chapter></div>
          </osisText>
        </osis>
        """;

    public const string OsisMilestones = """
        <?xml version="1.0" encoding="utf-8"?>
        <osis xmlns="http://www.bibletechnologies.net/2003/OSIS/namespace"><osisText osisIDWork="test" xml:lang="en">
        <header><work osisWork="test"><title>t</title></work></header>
        <div type="book" osisID="Ps"><chapter osisID="Ps.1"><title type="psalm">A title</title>
        <lg><l level="1"><verse sID="Ps.1.1" osisID="Ps.1.1"/>first line,</l><l level="2">second <divineName>LORD</divineName> line.<verse eID="Ps.1.1"/></l></lg>
        <p>between verses, not stored</p>
        <lg><l><verse sID="Ps.1.2" osisID="Ps.1.2"/>part one<verse eID="Ps.1.2"/></l>
        <l><verse sID="Ps.1.2" osisID="Ps.1.2"/>part two<verse eID="Ps.1.2"/></l></lg>
        </chapter></div>
        <div type="book" osisID="Rev"><chapter sID="Rev.22" osisID="Rev.22"/>
        <p><verse sID="Rev.22.21" osisID="Rev.22.21"/>the <transChange type="added">last</transChange> verse<verse eID="Rev.22.21"/></p>
        <chapter eID="Rev.22"/></div>
        </osisText></osis>
        """;

    public const string Zefania = """
        <XMLBIBLE biblename="Synthetic"><INFORMATION><title>Synthetic</title><language>GER</language><rights>from the file</rights></INFORMATION>
        <BIBLEBOOK bnumber="1"><CHAPTER cnumber="1"><VERS vnumber="1">alpha one</VERS><VERS vnumber="2">alpha two</VERS></CHAPTER></BIBLEBOOK>
        </XMLBIBLE>
        """;

    public static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    /// <summary>A catalogue entry for a synthetic file, with the right size and checksum.</summary>
    public static BibleCatalogEntry Entry(string id, BibleFileFormat format, byte[] content, string licence = BibleCatalog.PublicDomain,
        string? attribution = null, string? licenceUrl = null, string language = "en") => new()
    {
        Id = id,
        Name = "Synthetic " + id,
        Language = language,
        LanguageName = "Test",
        Scope = "Bible",
        Licence = licence,
        Attribution = attribution,
        LicenceUrl = licenceUrl,
        Format = format,
        Url = new Uri("https://raw.githubusercontent.com/example/synthetic/0000/" + id.ToLowerInvariant() + ".xml"),
        Bytes = content.Length,
        Sha256 = Convert.ToHexStringLower(SHA256.HashData(content)),
    };
}

/// <summary>Serves fixed bodies per URL; anything else is 404. Counts requests.</summary>
internal sealed class FakeServer : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new(StringComparer.Ordinal);

    public int Requests { get; private set; }

    public FakeServer Serve(BibleCatalogEntry entry, byte[] body) => Serve(entry.Url, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });

    public FakeServer Serve(Uri url, Func<HttpResponseMessage> response)
    {
        _routes[url.AbsoluteUri] = response;
        return this;
    }

    public HttpClient Client() => new(this, disposeHandler: false);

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
}

/// <summary>A response body that never delivers data until the read is cancelled.</summary>
internal sealed class NeverEndingStream : Stream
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

internal sealed class TempLibrary : IAsyncDisposable
{
    private readonly string _dir;

    private TempLibrary(string dir, LibraryDatabase db)
    {
        _dir = dir;
        Db = db;
    }

    public LibraryDatabase Db { get; }

    public string Path => Db.Path;

    public static async Task<TempLibrary> CreateAsync()
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pfc-bibles-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return new TempLibrary(dir, await LibraryDatabase.OpenAsync(System.IO.Path.Combine(dir, "library.db")));
    }

    public ValueTask DisposeAsync()
    {
        Db.Dispose();
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
            // best effort
        }

        return ValueTask.CompletedTask;
    }
}
