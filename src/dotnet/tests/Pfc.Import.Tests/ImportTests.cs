// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using Pfc.Domain;
using Pfc.Import;
using Pfc.Storage;

namespace Pfc.Import.Tests;

public class ImportTests
{
    private static FixtureSong[] SampleSongs() =>
    [
        new(1, "Psalm 42", ["Verse 1", "alpha first line", "alpha second line", "", "Refrein", "beta chorus line", "", "Couplet 2", "gamma é line", "", "Refrein", "beta chorus line"],
            Author: "Writer One; Writer Two", Copyright: "2001 Example Publishing", Reference: "123456", Vendor: 123456, Administrator: "Some Admin"),
        new(2, "Gezang 7", ["only block line one", "only block line two"], Reference: "0"),
        new(3, "Psalm 150", ["unlabelled one", "", "unlabelled two"]),
        new(4, "Song with € sign and ü", ["Intro", "delta intro", "", "Verse 1", "epsilon", "", "Slot", "zeta ending"], Reference: "777", Vendor: 99999),
        new(5, "No lyrics here", []),
        new(6, null, []),
        new(7, "Hallelujah 1", ["a"]),
        new(8, "Hallelujah 2", ["a"]),
        new(9, "Hallelujah 3", ["a"]),
        new(10, "Hymn 5000x", ["a"]),
        new(11, "Rare 4", ["a"]),
    ];

    [Fact]
    public async Task ImportsSongsWithSectionsMetadataAndIdempotency()
    {
        using var t = new TempDir();
        string legacy = LegacyFixture.Create(t.Sub("legacy"), SampleSongs());
        string lib = t.Sub("lib/library.db");
        var opts = new ImportOptions(legacy, lib, t.Sub("report.md"));

        ImportResult r = await ImportService.RunAsync(opts);
        Assert.Equal(11, r.Total);
        Assert.Equal(10, r.Created);
        Assert.Equal(0, r.Updated);
        Assert.Single(r.NotImported);
        Assert.Equal(6, r.NotImported[0].RowId);

        using (LibraryDatabase db = await LibraryDatabase.OpenAsync(lib))
        {
            Assert.Equal(10, await db.Songs.CountAsync());
            long id = (await db.Songs.FindIdBySourceKeyAsync("legacy:1"))!.Value;
            Song s = (await db.Songs.GetAsync(id))!;
            Assert.Equal("Psalm 42", s.Title);
            Assert.Equal("Psalm", s.Songbook);
            Assert.Equal(42, s.SongbookNumber);
            Assert.Equal(["Writer One", "Writer Two"], s.Authors);
            Assert.Equal("123456", s.CcliNumber);
            Assert.Equal("2001 Example Publishing", s.Copyright);
            Assert.Equal(["V1", "R", "V2"], s.Sections.Select(x => x.Label));
            Assert.Equal(["alpha first line", "alpha second line"], s.Sections[0].Lines);
            Assert.Equal("gamma é line", s.Sections[2].Lines[0]);
            Assert.Equal("Original", s.DefaultArrangement);
            Assert.Equal(["V1", "R", "V2", "R"], s.Arrangements[0].SectionLabels);
            // The default arrangement drives the slides: V1 R V2 R
            Assert.Equal(4, SlideGenerator.ForSong(s, null, Theme.Default).Count);

            Song s4 = (await db.Songs.GetAsync((await db.Songs.FindIdBySourceKeyAsync("legacy:4"))!.Value))!;
            Assert.Equal(["I", "V1", "E"], s4.Sections.Select(x => x.Label));
            Assert.Equal("777", s4.CcliNumber);
            Assert.Null((await db.Songs.GetAsync((await db.Songs.FindIdBySourceKeyAsync("legacy:2"))!.Value))!.CcliNumber); // reference_number "0"

            // searchable straight away
            Assert.Equal("Psalm 42", (await db.Songs.SearchAsync("Ps 42"))[0].Title);
        }

        // Idempotent re-run.
        ImportResult again = await ImportService.RunAsync(opts);
        Assert.Equal(0, again.Created);
        Assert.Equal(10, again.Updated);
        using (LibraryDatabase db = await LibraryDatabase.OpenAsync(lib))
        {
            Assert.Equal(10, await db.Songs.CountAsync());
        }
    }

    [Fact]
    public async Task InfersSongbooksConservatively()
    {
        using var t = new TempDir();
        string legacy = LegacyFixture.Create(t.Sub("legacy"), SampleSongs());
        ImportResult r = await ImportService.RunAsync(new ImportOptions(legacy, null, DryRun: true));
        Song Get(string key) => r.Songs.Single(s => s.SourceKey == key);
        Assert.Equal(("Psalm", 150), (Get("legacy:3").Songbook, Get("legacy:3").SongbookNumber));
        Assert.Equal(("Gezang", 7), (Get("legacy:2").Songbook, Get("legacy:2").SongbookNumber));
        // Unknown word used by three titles is accepted; used by one title it is not.
        Assert.Equal(("Hallelujah", 2), (Get("legacy:8").Songbook, Get("legacy:8").SongbookNumber));
        Assert.Null(Get("legacy:11").Songbook);
        Assert.Null(Get("legacy:10").Songbook); // "Hymn 5000x" is not a number
        Assert.Equal(3, r.InferredSongbooks["Hallelujah"]);
        Assert.Contains("rare", r.RejectedSongbookWords.Keys);
    }

    [Fact]
    public async Task ReportListsProblemsButNeverLyrics()
    {
        using var t = new TempDir();
        string legacy = LegacyFixture.Create(t.Sub("legacy"), SampleSongs());
        LegacyFixture.AddWordsRow(legacy, 3, Rtf.Make("extra record line"));
        string report = t.Sub("report.md");
        ImportResult r = await ImportService.RunAsync(new ImportOptions(legacy, t.Sub("lib.db"), report));
        string md = await File.ReadAllTextAsync(report);

        Assert.Contains("# Legacy import report", md);
        Assert.Contains("| Songs in the legacy library | 11 |", md);
        Assert.Contains("legacy row 6", md);                          // not imported
        Assert.Contains("Empty record", md);
        Assert.Contains("No lyrics text", md);                        // song 5
        Assert.Contains("vendor_id 99999 differs from the CCLI number 777", md); // song 4
        Assert.Contains("2 lyric records were joined", md);           // song 3
        Assert.Contains("Psalm: 2 songs", md);
        Assert.Contains("Administrator value present but not imported | 1", md);
        foreach (string lyric in new[] { "alpha first line", "beta chorus line", "gamma", "delta intro", "unlabelled one", "extra record line", "zeta ending" })
        {
            Assert.DoesNotContain(lyric, md);
        }

        Assert.Equal(r.Warnings.Count, md.Split('\n').Count(l => l.StartsWith("- legacy row", StringComparison.Ordinal)) - r.NotImported.Count);
    }

    [Fact]
    public async Task DryRunWritesNothing()
    {
        using var t = new TempDir();
        string legacy = LegacyFixture.Create(t.Sub("legacy"), SampleSongs());
        string lib = t.Sub("never.db");
        ImportResult r = await ImportService.RunAsync(new ImportOptions(legacy, lib, t.Sub("r.md"), DryRun: true));
        Assert.True(r.DryRun);
        Assert.False(File.Exists(lib));
        Assert.Equal(10, r.Songs.Count);
        Assert.Contains("dry run", await File.ReadAllTextAsync(t.Sub("r.md")));
    }

    [Fact]
    public async Task SourceFilesAreNeverModified()
    {
        using var t = new TempDir();
        string legacy = LegacyFixture.Create(t.Sub("legacy"), SampleSongs());
        string[] files = [Path.Combine(legacy, "Songs.db"), Path.Combine(legacy, "SongWords.db")];
        string[] before = files.Select(f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))).ToArray();
        string[] namesBefore = Directory.GetFiles(legacy).Select(Path.GetFileName).Order().ToArray()!;
        await ImportService.RunAsync(new ImportOptions(legacy, t.Sub("lib.db")));
        Assert.Equal(before, files.Select(f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))).ToArray());
        Assert.Equal(namesBefore, Directory.GetFiles(legacy).Select(Path.GetFileName).Order().ToArray()!);
    }

    [Fact]
    public void TheFixtureReallyNeedsTheCustomCollation()
    {
        using var t = new TempDir();
        string legacy = LegacyFixture.Create(t.Sub("legacy"), SampleSongs());
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(legacy, "Songs.db"), Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        c.Open();
        using SqliteCommand cmd = c.CreateCommand();
        cmd.CommandText = "SELECT rowid FROM song WHERE title = 'Psalm 42'";
        Assert.Throws<SqliteException>(() => cmd.ExecuteScalar());
        // ...but our reader copes.
        Assert.Equal(11, LegacyReader.Read(legacy).Songs.Count);
    }

    [Fact]
    public void ReaderToleratesMissingColumnsAndFindsDataSubfolder()
    {
        using var t = new TempDir();
        string root = t.Sub("legacy");
        LegacyFixture.Create(Path.Combine(root, "Data"), [new FixtureSong(1, "Title", ["line"], Reference: "5")], withAdministratorColumn: false, withVendorColumn: false);
        LegacyLibrary lib = LegacyReader.Read(root);
        Assert.Single(lib.Songs);
        Assert.Equal("5", lib.Songs[0].ReferenceNumber);
        Assert.Null(lib.Songs[0].VendorId);
        Assert.Contains(lib.Notes, n => n.Contains("administrator", StringComparison.Ordinal));
        Assert.Contains(lib.Notes, n => n.Contains("vendor_id", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingSongsDatabaseIsAClearError()
    {
        using var t = new TempDir();
        Directory.CreateDirectory(t.Path);
        Assert.Throws<FileNotFoundException>(() => LegacyReader.Read(t.Path));
    }

    [Fact]
    public async Task DecodesCodePageAndUnicodeEscapesInLyrics()
    {
        using var t = new TempDir();
        string rtf = @"{\rtf1\ansi\ansicpg1252\uc1\pard Caf\'e9 \u8364? na\'efve\par Lofzang \'96 \u8217?s\par}";
        string legacy = LegacyFixture.Create(t.Sub("legacy"), [new FixtureSong(1, "T", [], RawRtf: rtf)]);
        ImportResult r = await ImportService.RunAsync(new ImportOptions(legacy, null, DryRun: true));
        Assert.Equal(["Café € naïve", "Lofzang – ’s"], r.Songs[0].Sections[0].Lines);
    }

    [Fact]
    public async Task ExportsOpenLyrics()
    {
        using var t = new TempDir();
        string legacy = LegacyFixture.Create(t.Sub("legacy"), SampleSongs());
        string dir = t.Sub("ol");
        ImportResult r = await ImportService.RunAsync(new ImportOptions(legacy, null, null, dir, DryRun: true));
        Assert.Equal(10, r.Exported);
        string[] files = Directory.GetFiles(dir, "*.xml");
        Assert.Equal(10, files.Length);

        XNamespace ns = OpenLyricsExporter.Ns;
        XDocument doc = XDocument.Load(files.Single(f => Path.GetFileName(f).StartsWith("1-", StringComparison.Ordinal)));
        XElement song = doc.Root!;
        Assert.Equal(ns + "song", song.Name);
        Assert.Equal("0.9", (string?)song.Attribute("version"));
        XElement props = song.Element(ns + "properties")!;
        Assert.Equal("Psalm 42", (string?)props.Element(ns + "titles")!.Element(ns + "title"));
        Assert.Equal(["Writer One", "Writer Two"], props.Element(ns + "authors")!.Elements(ns + "author").Select(a => a.Value));
        Assert.Equal("123456", (string?)props.Element(ns + "ccliNo"));
        Assert.Equal("Psalm", (string?)props.Element(ns + "songbooks")!.Element(ns + "songbook")!.Attribute("name"));
        Assert.Equal("42", (string?)props.Element(ns + "songbooks")!.Element(ns + "songbook")!.Attribute("entry"));
        Assert.Equal("v1 c v2 c", (string?)props.Element(ns + "verseOrder"));
        XElement[] verses = song.Element(ns + "lyrics")!.Elements(ns + "verse").ToArray();
        Assert.Equal(["v1", "c", "v2"], verses.Select(v => (string?)v.Attribute("name")));
        XElement lines = verses[0].Element(ns + "lines")!;
        Assert.Equal("alpha first line", ((XText)lines.FirstNode!).Value);
        Assert.Single(lines.Elements(ns + "br"));
        Assert.Equal("alpha second line", ((XText)lines.LastNode!).Value);
    }

    [Fact]
    public void OpenLyricsOfALibrarySongWithoutOrderHasNoVerseOrder()
    {
        var song = new Song { Title = "T", Sections = [new SongSection(SectionKind.Verse, 1, ["a"]), new SongSection(SectionKind.Chorus, 1, ["b"])] };
        XDocument doc = OpenLyricsExporter.Export(song, DateTimeOffset.UnixEpoch);
        Assert.Null(doc.Root!.Element(OpenLyricsExporter.Ns + "properties")!.Element(OpenLyricsExporter.Ns + "verseOrder"));
    }

    [Fact]
    public async Task LargeLibraryImportsInReasonableTime()
    {
        using var t = new TempDir();
        FixtureSong[] many = Enumerable.Range(1, 2000).Select(i => new FixtureSong(i, $"Placeholder song {i}", ["Verse 1", $"line a {i}", "line b", "", "Chorus", "chorus line", "", "Verse 2", "line c"], Reference: i.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        string legacy = LegacyFixture.Create(t.Sub("legacy"), many);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        ImportResult r = await ImportService.RunAsync(new ImportOptions(legacy, t.Sub("lib.db")));
        Assert.Equal(2000, r.Created);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60), sw.Elapsed.ToString());
    }

    [Fact]
    public async Task CliWorksAndReturnsExitCodes()
    {
        using var t = new TempDir();
        string legacy = LegacyFixture.Create(t.Sub("legacy"), SampleSongs());
        var o = new StringWriter();
        var e = new StringWriter();
        int ok = await ImportCli.RunAsync(["--legacy-data", legacy, "--library", t.Sub("l.db"), "--report", t.Sub("r.md"), "--export-openlyrics", t.Sub("ol")], o, e);
        Assert.Equal(0, ok);
        Assert.Contains("Imported 10 new", o.ToString());
        Assert.True(File.Exists(t.Sub("r.md")));

        Assert.Equal(2, await ImportCli.RunAsync([], new StringWriter(), new StringWriter()));
        Assert.Equal(2, await ImportCli.RunAsync(["--legacy-data", legacy], new StringWriter(), new StringWriter()));
        Assert.Equal(2, await ImportCli.RunAsync(["--bogus"], new StringWriter(), new StringWriter()));
        Assert.Equal(2, await ImportCli.RunAsync(["--legacy-data"], new StringWriter(), new StringWriter()));
        Assert.Equal(0, await ImportCli.RunAsync(["--help"], new StringWriter(), new StringWriter()));
        var err = new StringWriter();
        Assert.Equal(1, await ImportCli.RunAsync(["--legacy-data", t.Sub("nothing"), "--library", t.Sub("x.db")], new StringWriter(), err));
        Assert.Contains("Import failed", err.ToString());
        var dry = new StringWriter();
        Assert.Equal(0, await ImportCli.RunAsync(["--legacy-data", legacy, "--dry-run"], dry, new StringWriter()));
        Assert.Contains("Dry run", dry.ToString());
    }
}
