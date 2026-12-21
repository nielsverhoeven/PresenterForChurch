// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Bibles.Tests;

public class CliTests
{
    private static BibleCatalog Catalog(params BibleCatalogEntry[] entries)
    {
        string items = string.Join(",", entries.Select(e =>
            $$"""{"id":"{{e.Id}}","name":"{{e.Name}}","language":"{{e.Language}}","languageName":"Test","scope":"Bible","licence":"Public domain","format":"{{e.Format.ToString().ToLowerInvariant()}}","url":"{{e.Url}}","bytes":{{e.Bytes}},"sha256":"{{e.Sha256}}"}"""));
        using var stream = new MemoryStream(Fixtures.Bytes(
            """{"version":1,"source":{"name":"Synthetic collection","url":"https://example.org","revision":"0000","licencesCheckedOn":"2026-01-01"},"translations":[""" + items + "]}"));
        return BibleCatalog.Parse(stream);
    }

    [Fact]
    public async Task ListShowsTheBuiltInCatalogue()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, await BiblesCli.RunAsync(["list", "--language", "nl"], output, error));
        Assert.Contains("SV ", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Public domain", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("KJV", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, error.ToString());
    }

    [Fact]
    public async Task InstallDownloadsIntoTheLibraryAndReportsFailures()
    {
        await using TempLibrary lib = await TempLibrary.CreateAsync();
        byte[] usfx = Fixtures.Bytes(Fixtures.Usfx);
        byte[] osis = Fixtures.Bytes(Fixtures.OsisContainers);
        BibleCatalogEntry a = Fixtures.Entry("AAA", BibleFileFormat.Usfx, usfx, language: "nl");
        BibleCatalogEntry b = Fixtures.Entry("BBB", BibleFileFormat.Osis, osis);
        BibleCatalogEntry gone = Fixtures.Entry("GONE", BibleFileFormat.Osis, osis);
        BibleCatalog catalog = Catalog(a, b, gone);
        using var server = new FakeServer().Serve(a, usfx).Serve(b, osis);
        using HttpClient http = server.Client();

        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, await BiblesCli.RunAsync(["install", "aaa", "--library", lib.Path], output, error, http, catalog));
        Assert.Contains("AAA      installed      10 verses", output.ToString(), StringComparison.Ordinal);

        Assert.Equal(1, await BiblesCli.RunAsync(["install", "--all", "--library", lib.Path], output, error, http, catalog));
        Assert.Contains("GONE     FAILED", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("2 of 3 translations installed.", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, server.Requests - 1); // AAA was skipped, BBB and GONE were requested
        Assert.Equal(["AAA", "BBB"], (await lib.Db.Bibles.ListAsync()).Select(x => x.TranslationId).Order());

        using var listed = new StringWriter();
        Assert.Equal(0, await BiblesCli.RunAsync(["list", "--library", lib.Path], listed, error, http, catalog));
        Assert.Contains("* AAA", listed.ToString(), StringComparison.Ordinal);
        Assert.Contains("  GONE", listed.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData]
    [InlineData("install", "SV")]
    [InlineData("install", "--library", "x.db")]
    [InlineData("install", "NOPE", "--library", "x.db")]
    [InlineData("install", "--all", "--language", "xx", "--library", "x.db")]
    [InlineData("install", "--all", "SV", "--library", "x.db")]
    [InlineData("list", "--bogus")]
    [InlineData("list", "--language")]
    [InlineData("remove", "SV")]
    public async Task WrongUsageExitsWithTwoAndTouchesNothing(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var server = new FakeServer();
        using HttpClient http = server.Client();
        Assert.Equal(2, await BiblesCli.RunAsync(args, output, error, http));
        Assert.NotEqual(string.Empty, error.ToString());
        Assert.Equal(0, server.Requests);
        Assert.False(File.Exists("x.db"));
    }

    [Fact]
    public async Task HelpPrintsUsage()
    {
        using var output = new StringWriter();
        Assert.Equal(0, await BiblesCli.RunAsync(["--help"], output, TextWriter.Null));
        Assert.Contains("pfc-bibles install", output.ToString(), StringComparison.Ordinal);
    }
}
