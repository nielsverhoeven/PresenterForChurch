// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Bibles.Tests;

public class CatalogTests
{
    private static BibleCatalog Parse(string translations) => ParseDocument(
        """{"version":1,"source":{"name":"n","url":"https://example.org","revision":"r","licencesCheckedOn":"2026-01-01"},"translations":[""" + translations + "]}");

    private static BibleCatalog ParseDocument(string json)
    {
        using var stream = new MemoryStream(Fixtures.Bytes(json));
        return BibleCatalog.Parse(stream);
    }

    private static string Entry(string id = "TST", string licence = "Public domain", string url = "https://raw.githubusercontent.com/example/x/0/t.xml",
        string extra = "", string sha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa") =>
        $$"""{"id":"{{id}}","name":"Test","language":"en","languageName":"English","scope":"Bible","licence":"{{licence}}","format":"usfx","url":"{{url}}","bytes":10,"sha256":"{{sha}}"{{extra}}}""";

    [Fact]
    public void BuiltInCatalogueLoadsAndEveryEntryIsFreeToUse()
    {
        BibleCatalog c = BibleCatalog.Default;
        Assert.True(c.Translations.Count >= 40);
        Assert.Equal(c.Translations.Count, c.Translations.Select(t => t.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Matches("^[0-9a-f]{40}$", c.Source.Revision);
        foreach (BibleCatalogEntry e in c.Translations)
        {
            Assert.True(BibleCatalog.IsAcceptedLicence(e.Licence), e.Id);
            Assert.Equal("https", e.Url.Scheme);
            Assert.Contains(c.Source.Revision, e.Url.AbsoluteUri, StringComparison.Ordinal);
            Assert.True(e.IsPublicDomain || (!string.IsNullOrWhiteSpace(e.Attribution) && e.LicenceUrl!.StartsWith("https://creativecommons.org/", StringComparison.Ordinal)), e.Id);
            Assert.StartsWith(e.Licence, e.LicenceNote, StringComparison.Ordinal);
        }

        Assert.Equal("nl", c.Find("sv")!.Language);
        Assert.NotNull(c.Find("KJV"));
        Assert.Null(c.Find("NOPE"));
        Assert.Contains(c.ForLanguage("pt"), e => e.Language == "pt-BR");
        Assert.DoesNotContain(c.ForLanguage("pt-BR"), e => e.Language == "pt");
        Assert.Empty(c.ForLanguage("xx"));
    }

    [Fact]
    public void LicenceNoteCarriesAttributionAndLicenceUrl()
    {
        BibleCatalogEntry e = Fixtures.Entry("CC", BibleFileFormat.Usfx, [1], "CC BY-SA 4.0", "© 2000 Somebody.", "https://creativecommons.org/licenses/by-sa/4.0/");
        Assert.Equal("CC BY-SA 4.0. © 2000 Somebody. https://creativecommons.org/licenses/by-sa/4.0/", e.LicenceNote);
        Assert.Equal("Public domain", Fixtures.Entry("PD", BibleFileFormat.Usfx, [1]).LicenceNote);
    }

    [Fact]
    public void ParseAcceptsAValidEntry()
    {
        BibleCatalog c = Parse(Entry() + "," + Entry("CC", "CC BY 4.0", extra: ""","attribution":"© Someone","licenceUrl":"https://creativecommons.org/licenses/by/4.0/" """));
        Assert.Equal(2, c.Translations.Count);
        Assert.Equal(BibleFileFormat.Usfx, c.Translations[0].Format);
    }

    [Theory]
    [InlineData("CC BY-NC 4.0")]
    [InlineData("CC BY-ND 4.0")]
    [InlineData("Copyrighted, free for personal use")]
    [InlineData("")]
    public void ParseRejectsLicencesThatAreNotFree(string licence) =>
        Assert.Throws<FormatException>(() => Parse(Entry(licence: licence, extra: ""","attribution":"x","licenceUrl":"https://example.org" """)));

    [Fact]
    public void ParseRejectsUnsafeOrIncompleteEntries()
    {
        Assert.Throws<FormatException>(() => Parse(Entry(url: "http://raw.githubusercontent.com/example/x/0/t.xml")));
        Assert.Throws<FormatException>(() => Parse(Entry(url: "https://downloads.example.org/t.xml")));
        Assert.Throws<FormatException>(() => Parse(Entry(sha: "ABC")));
        Assert.Throws<FormatException>(() => Parse(Entry(id: "bad id")));
        Assert.Throws<FormatException>(() => Parse(Entry() + "," + Entry()));
        Assert.Throws<FormatException>(() => Parse(Entry(licence: "CC BY 4.0")));
        Assert.Throws<FormatException>(() => ParseDocument("{not json"));
        Assert.Throws<FormatException>(() => ParseDocument("""{"version":2,"translations":[]}"""));
    }
}
