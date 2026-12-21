// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Storage.Tests;

public class UsageTests
{
    private static DateTimeOffset D(int month, int day) => new(2026, month, day, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task LogsOncePerSongPerServiceAndReportsPerPeriod()
    {
        await using var t = await TestDb.CreateAsync();
        // Two services in the period (service 1 and 2), one outside (3).
        Assert.True(await t.Db.Usage.LogAsync(new SongUsage(10, "Song A", "111", 1, D(11, 1))));
        Assert.False(await t.Db.Usage.LogAsync(new SongUsage(10, "Song A", "111", 1, D(11, 1).AddMinutes(20))));
        Assert.True(await t.Db.Usage.LogAsync(new SongUsage(11, "Song, with \"comma\"", null, 1, D(11, 1))));
        Assert.True(await t.Db.Usage.LogAsync(new SongUsage(10, "Song A", "111", 2, D(11, 8))));
        Assert.True(await t.Db.Usage.LogAsync(new SongUsage(10, "Song A", "111", 3, D(12, 20))));

        IReadOnlyList<UsageReportRow> rows = await t.Db.Usage.GetReportAsync(D(11, 1).AddDays(-1), D(11, 30));
        Assert.Equal(2, rows.Count);
        Assert.Equal(("Song A", "111", 2), (rows[0].Title, rows[0].CcliNumber, rows[0].Uses));
        Assert.Equal(1, rows[1].Uses);

        IReadOnlyList<SongUsage> detail = await t.Db.Usage.GetAsync(D(11, 1).AddDays(-1), D(11, 30));
        Assert.Equal(3, detail.Count);
        Assert.Single(await t.Db.Usage.GetAsync(D(12, 1), D(12, 31)));
        Assert.Empty(await t.Db.Usage.GetAsync(D(1, 1), D(2, 1)));
    }

    [Fact]
    public async Task ServiceZeroIsNotDeduplicated()
    {
        await using var t = await TestDb.CreateAsync();
        Assert.True(await t.Db.Usage.LogAsync(new SongUsage(1, "A", null, 0, D(1, 1))));
        Assert.True(await t.Db.Usage.LogAsync(new SongUsage(1, "A", null, 0, D(1, 8))));
    }

    [Fact]
    public async Task CsvIsEscapedAndPeriodBound()
    {
        await using var t = await TestDb.CreateAsync();
        await t.Db.Usage.LogAsync(new SongUsage(10, "Song A", "111", 1, D(11, 1)));
        await t.Db.Usage.LogAsync(new SongUsage(11, "Song, with \"comma\"", null, 1, D(11, 1)));
        await t.Db.Usage.LogAsync(new SongUsage(10, "Song A", "111", 2, D(11, 8)));
        using var sw = new StringWriter(CultureInfo.InvariantCulture);
        await t.Db.Usage.WriteCsvAsync(D(11, 1).AddDays(-1), D(11, 30), sw);
        string[] lines = sw.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Title,CCLI song number,Uses,First used (UTC),Last used (UTC)", lines[0]);
        Assert.Equal("Song A,111,2,2026-11-01,2026-11-08", lines[1]);
        Assert.Equal("\"Song, with \"\"comma\"\"\",,1,2026-11-01,2026-11-01", lines[2]);
        Assert.Equal(3, lines.Length);
    }

    [Fact]
    public async Task CsvUsesSemicolonsWhenAskedAndQuotesThem()
    {
        await using var t = await TestDb.CreateAsync();
        await t.Db.Usage.LogAsync(new SongUsage(10, "Song; with semicolon, and comma", "111", 1, D(11, 1)));
        using var sw = new StringWriter(CultureInfo.InvariantCulture);
        await t.Db.Usage.WriteCsvAsync(D(11, 1).AddDays(-1), D(11, 30), sw, ';');
        string[] lines = sw.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Title;CCLI song number;Uses;First used (UTC);Last used (UTC)", lines[0]);
        Assert.Equal("\"Song; with semicolon, and comma\";111;1;2026-11-01;2026-11-01", lines[1]);
    }

    [Theory]
    [InlineData("nl-NL", ';')]
    [InlineData("de-DE", ';')]
    [InlineData("en-US", ',')]
    [InlineData("en-GB", ',')]
    public void The_separator_follows_the_decimal_separator_of_the_culture(string name, char expected)
    {
        // With invariant globalization every culture formats like the invariant one: build the format by hand so that the test is independent of that.
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = expected == ';' ? "," : ".";
        Assert.Equal(expected, UsageRepository.SeparatorFor(culture));
        Assert.NotEmpty(name);
    }

    [Fact]
    public async Task ReportMatchesTheServicesPlayed()
    {
        // End to end with Pfc.Show-like usage: 3 services, song 1 in all three, song 2 in two.
        await using var t = await TestDb.CreateAsync();
        long[][] services = [[1, 2], [1], [1, 2]];
        for (int s = 0; s < services.Length; s++)
        {
            foreach (long song in services[s])
            {
                await t.Db.Usage.LogAsync(new SongUsage(song, "Song " + song, "C" + song, s + 1, D(10, 1 + 7 * s)));
                await t.Db.Usage.LogAsync(new SongUsage(song, "Song " + song, "C" + song, s + 1, D(10, 1 + 7 * s))); // went live again: ignored
            }
        }

        IReadOnlyList<UsageReportRow> rows = await t.Db.Usage.GetReportAsync(D(10, 1).AddDays(-1), D(11, 1));
        Assert.Equal([3, 2], rows.Select(r => r.Uses));
    }
}
