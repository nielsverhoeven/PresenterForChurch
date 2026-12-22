// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using Pfc.Domain;

namespace Pfc.Bibles.Tests;

public class DownloaderTests
{
    private sealed class Recorder : IProgress<BibleInstallProgress>
    {
        public List<BibleInstallProgress> Items { get; } = [];

        public void Report(BibleInstallProgress value)
        {
            lock (Items)
            {
                Items.Add(value);
            }
        }
    }

    private static int TempFiles(TempLibrary lib) => Directory.GetFiles(Path.GetDirectoryName(lib.Path)!, "pfc-bible-*.tmp").Length;

    [Fact]
    public async Task InstallsUsfxOsisAndZefaniaWithLicenceNote()
    {
        await using TempLibrary lib = await TempLibrary.CreateAsync();
        byte[] usfx = Fixtures.Bytes(Fixtures.Usfx);
        byte[] osis = Fixtures.Bytes(Fixtures.OsisMilestones);
        byte[] zef = Fixtures.Bytes(Fixtures.Zefania);
        BibleCatalogEntry a = Fixtures.Entry("USFXT", BibleFileFormat.Usfx, usfx, "CC BY 4.0", "© Synthetic", "https://creativecommons.org/licenses/by/4.0/", "pt-BR");
        BibleCatalogEntry b = Fixtures.Entry("OSIST", BibleFileFormat.Osis, osis);
        BibleCatalogEntry c = Fixtures.Entry("ZEFT", BibleFileFormat.Zefania, zef, language: "de");
        using var server = new FakeServer().Serve(a, usfx).Serve(b, osis).Serve(c, zef);
        using HttpClient http = server.Client();
        var downloader = new BibleDownloader(lib.Db.Bibles, http) { TempDirectory = Path.GetDirectoryName(lib.Path)! };
        var progress = new Recorder();

        Bible installed = await downloader.InstallAsync(a, progress);
        Assert.Equal(new Bible("USFXT", "Synthetic USFXT", "pt", "CC BY 4.0. © Synthetic. https://creativecommons.org/licenses/by/4.0/"), installed);
        Assert.Equal(10, await lib.Db.Bibles.CountVersesAsync("USFXT"));
        Assert.Equal("gamma sixteen", (await lib.Db.Bibles.GetPassageAsync("USFXT", BibleReference.Parse("John 3:16")))!.Verses[0].Text);
        Assert.Equal([BibleInstallStage.Downloading, BibleInstallStage.Verifying, BibleInstallStage.Importing, BibleInstallStage.Done],
            progress.Items.Select(p => p.Stage).Distinct());

        await downloader.InstallAsync(b);
        // The two fragments of Psalm 1:2 are joined.
        Assert.Equal(["first line, second LORD line.", "part one part two"],
            (await lib.Db.Bibles.GetPassageAsync("OSIST", BibleReference.Parse("Ps 1")))!.Verses.Select(v => v.Text));

        Bible z = await downloader.InstallAsync(c);
        Assert.Equal(("Synthetic ZEFT", "de", "Public domain"), (z.Name, z.Language, z.LicenceNote));
        Assert.Equal(2, await lib.Db.Bibles.CountVersesAsync("ZEFT"));

        Assert.All(await downloader.GetStatusAsync(), s => Assert.False(s.IsInstalled));
        await lib.Db.Bibles.ImportVersesAsync(new Bible("KJV", "Stand-in", "en", null), [new BibleVerse(1, 1, 1, "synthetic")]);
        BibleCatalogStatus kjv = Assert.Single(await downloader.GetStatusAsync(), s => s.IsInstalled);
        Assert.Equal(("KJV", "Stand-in"), (kjv.Entry.Id, kjv.Installed!.Name));
        Assert.Equal(0, TempFiles(lib));
    }

    [Fact]
    public async Task AWrongChecksumOrSizeChangesNothing()
    {
        await using TempLibrary lib = await TempLibrary.CreateAsync();
        byte[] good = Fixtures.Bytes(Fixtures.Usfx);
        BibleCatalogEntry entry = Fixtures.Entry("T", BibleFileFormat.Usfx, good);
        using var server = new FakeServer().Serve(entry, good);
        using HttpClient http = server.Client();
        var downloader = new BibleDownloader(lib.Db.Bibles, http) { TempDirectory = Path.GetDirectoryName(lib.Path)! };
        await downloader.InstallAsync(entry);

        byte[] tampered = (byte[])good.Clone();
        tampered[^10] ^= 0x20;
        server.Serve(entry, tampered);
        BibleDownloadException ex = await Assert.ThrowsAsync<BibleDownloadException>(() => downloader.InstallAsync(entry));
        Assert.Contains("does not match", ex.Message, StringComparison.Ordinal);

        server.Serve(entry, [.. good, .. good]);
        ex = await Assert.ThrowsAsync<BibleDownloadException>(() => downloader.InstallAsync(entry));
        Assert.Contains("larger", ex.Message, StringComparison.Ordinal);

        server.Serve(entry, good[..100]);
        await Assert.ThrowsAsync<BibleDownloadException>(() => downloader.InstallAsync(entry));

        // The translation installed first is still complete.
        Assert.Equal(10, await lib.Db.Bibles.CountVersesAsync("T"));
        Assert.Equal(0, TempFiles(lib));
    }

    [Fact]
    public async Task ServerErrorsBrokenFilesAndPlainHttpAreReported()
    {
        await using TempLibrary lib = await TempLibrary.CreateAsync();
        byte[] broken = Fixtures.Bytes("<usfx><book id=\"GEN\"><c id=\"1\"/><v id=\"1\"/>text");
        byte[] empty = Fixtures.Bytes("<usfx><book id=\"TOB\"><c id=\"1\"/><v id=\"1\"/>text<ve/></book></usfx>");
        BibleCatalogEntry missing = Fixtures.Entry("MISSING", BibleFileFormat.Usfx, broken);
        BibleCatalogEntry bad = Fixtures.Entry("BROKEN", BibleFileFormat.Usfx, broken);
        BibleCatalogEntry none = Fixtures.Entry("EMPTY", BibleFileFormat.Usfx, empty);
        BibleCatalogEntry plain = Fixtures.Entry("PLAIN", BibleFileFormat.Usfx, empty) with { Url = new Uri("http://raw.githubusercontent.com/x.xml") };
        BibleCatalogEntry failing = Fixtures.Entry("FAILING", BibleFileFormat.Usfx, empty);
        using var server = new FakeServer().Serve(bad, broken).Serve(none, empty)
            .Serve(failing.Url, () => throw new HttpRequestException("connection refused"));
        using HttpClient http = server.Client();
        var downloader = new BibleDownloader(lib.Db.Bibles, http) { TempDirectory = Path.GetDirectoryName(lib.Path)! };

        Assert.Contains("404", (await Assert.ThrowsAsync<BibleDownloadException>(() => downloader.InstallAsync(missing))).Message, StringComparison.Ordinal);
        Assert.Contains("could not be converted", (await Assert.ThrowsAsync<BibleDownloadException>(() => downloader.InstallAsync(bad))).Message, StringComparison.Ordinal);
        Assert.Contains("could not be converted", (await Assert.ThrowsAsync<BibleDownloadException>(() => downloader.InstallAsync(none))).Message, StringComparison.Ordinal);
        Assert.Contains("HTTPS", (await Assert.ThrowsAsync<BibleDownloadException>(() => downloader.InstallAsync(plain))).Message, StringComparison.Ordinal);
        Assert.Contains("connection refused", (await Assert.ThrowsAsync<BibleDownloadException>(() => downloader.InstallAsync(failing))).Message, StringComparison.Ordinal);
        Assert.Empty(await lib.Db.Bibles.ListAsync());
        Assert.Equal(0, TempFiles(lib));
    }

    [Fact]
    public async Task AStalledDownloadARedirectAndALockedLibraryAreReportedPerTranslation()
    {
        await using TempLibrary lib = await TempLibrary.CreateAsync();
        byte[] good = Fixtures.Bytes(Fixtures.Usfx);
        BibleCatalogEntry stalled = Fixtures.Entry("STALLED", BibleFileFormat.Usfx, good);
        BibleCatalogEntry moved = Fixtures.Entry("MOVED", BibleFileFormat.Usfx, good);
        BibleCatalogEntry ok = Fixtures.Entry("OK", BibleFileFormat.Usfx, good);
        using var never = new NeverEndingStream();
        using var server = new FakeServer().Serve(ok, good)
            .Serve(stalled.Url, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(never) })
            .Serve(moved.Url, () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(good),
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://elsewhere.example/moved.xml"),
            });
        using HttpClient http = server.Client();
        var downloader = new BibleDownloader(lib.Db.Bibles, http) { TempDirectory = Path.GetDirectoryName(lib.Path)!, IdleTimeout = TimeSpan.FromMilliseconds(200) };

        IReadOnlyList<BibleInstallResult> results = await downloader.InstallManyAsync([stalled, moved, ok]);
        Assert.Equal([false, false, true], results.Select(r => r.Succeeded));
        Assert.Contains("stopped sending data", results[0].Error, StringComparison.Ordinal);
        Assert.Contains("another server", results[1].Error, StringComparison.Ordinal);
        Assert.Equal(0, TempFiles(lib));

        // A library file that is not a database: the failure is reported, not thrown raw.
        string broken = Path.Combine(Path.GetDirectoryName(lib.Path)!, "not-a-library.db");
        await File.WriteAllTextAsync(broken, new string('x', 5000));
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, await BiblesCli.RunAsync(["install", "SV", "--library", broken], output, error, http));
        Assert.Equal(1, await BiblesCli.RunAsync(["list", "--library", broken], output, error, http));
        Assert.Contains("could not be", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailureCarriesAMachineReadableReason()
    {
        await using TempLibrary lib = await TempLibrary.CreateAsync();
        byte[] good = Fixtures.Bytes(Fixtures.Usfx);
        byte[] broken = Fixtures.Bytes("<usfx><book id=\"GEN\"><c id=\"1\"/><v id=\"1\"/>text");
        BibleCatalogEntry missing = Fixtures.Entry("MISSING", BibleFileFormat.Usfx, good);
        BibleCatalogEntry longer = Fixtures.Entry("LONGER", BibleFileFormat.Usfx, good);
        BibleCatalogEntry shorter = Fixtures.Entry("SHORTER", BibleFileFormat.Usfx, good);
        BibleCatalogEntry bad = Fixtures.Entry("BROKEN", BibleFileFormat.Usfx, broken);
        BibleCatalogEntry offline = Fixtures.Entry("OFFLINE", BibleFileFormat.Usfx, good);
        BibleCatalogEntry plain = Fixtures.Entry("PLAIN", BibleFileFormat.Usfx, good) with { Url = new Uri("http://raw.githubusercontent.com/x.xml") };
        using var server = new FakeServer().Serve(longer, [.. good, .. good]).Serve(shorter, good[..100]).Serve(bad, broken)
            .Serve(offline.Url, () => throw new HttpRequestException("connection refused"));
        using HttpClient http = server.Client();
        var downloader = new BibleDownloader(lib.Db.Bibles, http) { TempDirectory = Path.GetDirectoryName(lib.Path)! };

        IReadOnlyList<BibleInstallResult> results = await downloader.InstallManyAsync([missing, longer, shorter, bad, offline, plain]);

        Assert.Equal(
            [BibleDownloadError.ServerStatus, BibleDownloadError.TooLarge, BibleDownloadError.Mismatch, BibleDownloadError.Conversion,
                BibleDownloadError.Network, BibleDownloadError.NotHttps],
            results.Select(r => r.Failure!.Error));
        Assert.All(results, r =>
        {
            Assert.Equal(r.Entry.Name, r.Failure!.TranslationName);
            Assert.Equal(r.Failure.Message, r.Error);
        });
        Assert.Equal("404", results[0].Failure!.Detail);
        Assert.Null(results[1].Failure!.Detail);
        Assert.False(string.IsNullOrWhiteSpace(results[3].Failure!.Detail));
        Assert.Equal("connection refused", results[4].Failure!.Detail);
    }

    [Fact]
    public async Task InstalledIdsAreComparedExactly()
    {
        await using TempLibrary lib = await TempLibrary.CreateAsync();
        await lib.Db.Bibles.ImportVersesAsync(new Bible("kjv", "Lower case", "en", null), [new BibleVerse(1, 1, 1, "synthetic")]);
        await lib.Db.Bibles.ImportVersesAsync(new Bible("KJV", "Upper case", "en", null), [new BibleVerse(1, 1, 1, "synthetic")]);
        using var server = new FakeServer();
        using HttpClient http = server.Client();
        BibleCatalogStatus kjv = Assert.Single(await new BibleDownloader(lib.Db.Bibles, http).GetStatusAsync(), s => s.IsInstalled);
        Assert.Equal("Upper case", kjv.Installed!.Name);
    }

    [Fact]
    public async Task CancellationStopsWithoutStoringAnything()
    {
        await using TempLibrary lib = await TempLibrary.CreateAsync();
        byte[] good = Fixtures.Bytes(Fixtures.Usfx);
        BibleCatalogEntry entry = Fixtures.Entry("T", BibleFileFormat.Usfx, good);
        using var server = new FakeServer().Serve(entry, good);
        using HttpClient http = server.Client();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new BibleDownloader(lib.Db.Bibles, http).InstallAsync(entry, null, cts.Token));
        Assert.Empty(await lib.Db.Bibles.ListAsync());
    }

    [Fact]
    public async Task InstallManyContinuesAfterAFailureAndSkipsWhatIsInstalled()
    {
        await using TempLibrary lib = await TempLibrary.CreateAsync();
        byte[] usfx = Fixtures.Bytes(Fixtures.Usfx);
        byte[] osis = Fixtures.Bytes(Fixtures.OsisContainers);
        BibleCatalogEntry a = Fixtures.Entry("A", BibleFileFormat.Usfx, usfx);
        BibleCatalogEntry gone = Fixtures.Entry("GONE", BibleFileFormat.Usfx, usfx);
        BibleCatalogEntry b = Fixtures.Entry("B", BibleFileFormat.Osis, osis);
        using var server = new FakeServer().Serve(a, usfx).Serve(b, osis);
        using HttpClient http = server.Client();
        var downloader = new BibleDownloader(lib.Db.Bibles, http) { TempDirectory = Path.GetDirectoryName(lib.Path)! };

        IReadOnlyList<BibleInstallResult> first = await downloader.InstallManyAsync([a, gone, b]);
        Assert.Equal([true, false, true], first.Select(r => r.Succeeded));
        Assert.Contains("404", first[1].Error, StringComparison.Ordinal);
        Assert.Equal(["A", "B"], (await lib.Db.Bibles.ListAsync()).Select(x => x.TranslationId).Order());
        Assert.Equal(3, server.Requests);

        IReadOnlyList<BibleInstallResult> second = await downloader.InstallManyAsync([a, b]);
        Assert.All(second, r => Assert.True(r.Succeeded));
        Assert.Equal(3, server.Requests);

        await downloader.InstallManyAsync([a], skipInstalled: false);
        Assert.Equal(4, server.Requests);
    }
}
