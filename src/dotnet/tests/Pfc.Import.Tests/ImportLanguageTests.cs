// SPDX-License-Identifier: GPL-3.0-only
using System.Text.RegularExpressions;
using Pfc.Domain;
using Pfc.Import;

namespace Pfc.Import.Tests;

public class ImportLanguageTests
{
    private static FixtureSong[] Songs() =>
    [
        new(1, "Placeholder 1", ["first placeholder line"], Reference: "777", Vendor: 99999, Administrator: "Someone"),
        new(2, "No text", []),
        new(3, null, []),
    ];

    private static FixtureItem[] Items() =>
    [
        new(1, "Clip", [new FixtureSlide([])]),
        new(7, "Psalm 23 (XYZ)", [new FixtureSlide([new FixtureText("placeholder reading", 5)])]),
    ];

    private static string Source(TempDir t)
    {
        string root = t.Sub("legacy");
        LegacyFixture.Create(Path.Join(root, "Data"), Songs());
        ScheduleFixture.Create(Path.Join(root, "2026-02-01.ewsx"), Items());
        File.WriteAllText(Path.Join(root, "broken.ewsx"), "not a zip");
        return root;
    }

    [Fact]
    public void AllLanguagesHaveTheSameKeysAndPlaceholders()
    {
        static string[] Placeholders(string value) => Regex.Matches(value, @"\{\d+[^}]*\}").Select(m => m.Value).Order(StringComparer.Ordinal).ToArray();
        IReadOnlyDictionary<string, string> english = ImportText.Table(UiLanguages.Default);
        Assert.NotEmpty(english);
        foreach (UiLanguage language in UiLanguages.All)
        {
            IReadOnlyDictionary<string, string> table = ImportText.Table(language.Code);
            Assert.Equal(english.Keys.Order(StringComparer.Ordinal), table.Keys.Order(StringComparer.Ordinal));
            foreach ((string key, string value) in english)
            {
                Assert.False(string.IsNullOrWhiteSpace(table[key]), $"{language.Code}: {key}");
                Assert.True(Placeholders(value).SequenceEqual(Placeholders(table[key])), $"{language.Code}: {key}");
            }
        }
    }

    [Theory]
    [InlineData("nl", "## Samenvatting", "## Niet geïmporteerde liederen", "## Diensten")]
    [InlineData("de", "## Zusammenfassung", "## Nicht importierte Lieder", "## Gottesdienste")]
    [InlineData("fr", "## Résumé", "## Chants non importés", "## Cultes")]
    public async Task ReportIsWrittenInTheChosenLanguage(string language, string summary, string notImported, string services)
    {
        using var t = new TempDir();
        string root = Source(t);
        ImportResult r = await ImportService.RunAsync(new ImportOptions(root, t.Sub("lib.db"), t.Sub("r.md"), Schedules: root, Language: language));
        string md = await File.ReadAllTextAsync(t.Sub("r.md"));

        Assert.Contains(summary, md, StringComparison.Ordinal);
        Assert.Contains(notImported, md, StringComparison.Ordinal);
        Assert.Contains(services, md, StringComparison.Ordinal);
        foreach (string english in new[]
        {
            "Legacy import report", "Generated", "Summary", "Count", "Songs not imported", "Songs imported with a warning", "Songs in the legacy library",
            "legacy row", "Songbooks inferred", "None.", "## Services", "Schedule files", "Items not imported", "Service items with a note",
            "No lyrics text", "Empty record", "untitled", "Video items", "is not loaded", "vendor_id 99999 differs",
        })
        {
            Assert.DoesNotContain(english, md, StringComparison.Ordinal);
        }

        Assert.Equal(md, ImportReport.Render(r, DateTimeOffset.UtcNow, language), ignoreLineEndingDifferences: true);
        Assert.StartsWith("# Legacy import report", ImportReport.Render(r, DateTimeOffset.UtcNow), StringComparison.Ordinal);
    }

    [Fact]
    public async Task IssuesAndNotesAreDutchWhenAskedFor()
    {
        using var t = new TempDir();
        string root = Source(t);
        ImportResult r = await ImportService.RunAsync(new ImportOptions(root, null, DryRun: true, Schedules: root, Language: "nl"));

        Assert.Equal("Leeg record: geen titel en geen liedtekst.", Assert.Single(r.NotImported).Message);
        Assert.Contains(r.Warnings, w => w.Message == "Geen liedtekst.");
        Assert.Contains(r.Warnings, w => w.Message == "vendor_id 99999 wijkt af van het CCLI-nummer 777; reference_number is gebruikt.");
        Assert.Contains(r.Schedules!.Issues, i => i.Message.StartsWith("Video’s worden nog niet ondersteund", StringComparison.Ordinal));
        Assert.StartsWith("Het bestand kon niet worden gelezen (", Assert.Single(r.Schedules.Unreadable).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CliTakesALanguage()
    {
        using var t = new TempDir();
        string root = Source(t);
        using var output = new StringWriter();
        using var errors = new StringWriter();
        Assert.Equal(0, await ImportCli.RunAsync(["--legacy-data", root, "--dry-run", "--report", t.Sub("r.md"), "--language", "de"], output, errors));
        Assert.Contains("## Zusammenfassung", await File.ReadAllTextAsync(t.Sub("r.md")), StringComparison.Ordinal);
        Assert.Equal(2, await ImportCli.RunAsync(["--legacy-data", root, "--dry-run", "--language", "xx"], output, errors));
        Assert.Equal(2, await ImportCli.RunAsync(["--legacy-data", root, "--dry-run", "--language"], output, errors));
    }
}
