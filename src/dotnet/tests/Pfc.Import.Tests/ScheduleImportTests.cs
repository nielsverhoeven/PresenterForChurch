// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using Pfc.Domain;
using Pfc.Import;
using Pfc.Storage;

namespace Pfc.Import.Tests;

public class ScheduleImportTests
{
    private static readonly byte[] PngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];
    private static readonly byte[] JpgBytes = [0xFF, 0xD8, 0xFF, 0xE0, 5, 6, 7, 8];

    private static FixtureSong[] Songs() =>
    [
        new(1, "Psalm 42", ["Verse 1", "alpha first line", "alpha second line", "", "Refrein", "beta chorus line"]),
        new(2, "Second placeholder song", ["only line"]),
    ];

    private static FixtureItem[] Items() =>
    [
        // A song from the library; the footer (style 8) and a hidden box must not matter.
        new(6, "Psalm 42", [new FixtureSlide([new FixtureText("alpha first line\nalpha second line", 4), new FixtureText("footer placeholder", 8)])], Uid: LegacyFixture.ItemUid(1)),
        // A song that only exists in the schedule: its lyrics (style 4) become text slides.
        new(6, "Schedule-only song", [
            new FixtureSlide([new FixtureText("omega one\nomega two", 4), new FixtureText("footer placeholder", 8), new FixtureText("hidden placeholder", 5, Hidden: true)]),
            new FixtureSlide([new FixtureText("omega three", 4)]),
        ], Uid: "{NOT-IN-LIBRARY}"),
        // A reading in a translation that is loaded, and one in a translation that is not.
        new(7, "Johannes 3:16-18 (TST)", [new FixtureSlide([new FixtureText("gamma sixteen", 5), new FixtureText("hidden title", 6, Hidden: true)])]),
        new(7, "Psalm 23 (XYZ)", [new FixtureSlide([new FixtureText("delta reading text", 5)])]),
        // Custom slides: text, a picture only, text with a picture behind it.
        new(8, "Announcements", [
            new FixtureSlide([new FixtureText("Welcome placeholder", 6)]),
            new FixtureSlide([], [new FixtureImage("small.png", PngBytes, 0.2, 0.2), new FixtureImage("poster.jpg", JpgBytes)]),
            new FixtureSlide([new FixtureText("Notice placeholder", 2)], [new FixtureImage("back.jpg", JpgBytes), new FixtureImage("logo.png", PngBytes, 0.1, 0.1)]),
        ]),
        new(2, "Background picture", [new FixtureSlide([], [new FixtureImage("picture.png", PngBytes)])]),
        new(1, "Clip", [new FixtureSlide([])]),
        new(10, "Slide show", [new FixtureSlide([])]),
        new(3, "Live feed", [new FixtureSlide([])]),
        new(8, "Empty presentation", [new FixtureSlide([new FixtureText("hidden only", 6, Hidden: true)])]),
    ];

    private static async Task LoadBibleAsync(string library)
    {
        using LibraryDatabase db = await LibraryDatabase.OpenAsync(library);
        string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <XMLBIBLE biblename="Test" type="x-bible">
              <INFORMATION><title>Test</title><language>NLD</language><rights>Synthetic test data</rights></INFORMATION>
              <BIBLEBOOK bnumber="43" bname="John"><CHAPTER cnumber="3">
                <VERS vnumber="16">gamma sixteen</VERS><VERS vnumber="17">gamma seventeen</VERS><VERS vnumber="18">gamma eighteen</VERS>
              </CHAPTER></BIBLEBOOK>
            </XMLBIBLE>
            """;
        await db.Bibles.ImportZefaniaAsync(new MemoryStream(Encoding.UTF8.GetBytes(xml)), "TST");
    }

    [Fact]
    public async Task ImportsSchedulesAsServicesWithLinkedSongsReadingsTextAndImages()
    {
        using var t = new TempDir();
        string root = t.Sub("legacy");
        LegacyFixture.Create(Path.Combine(root, "Profiles", "Team", "v6.1", "Databases", "Data"), Songs());
        ScheduleFixture.Create(Path.Combine(root, "Evening", "2026-12-13", "2026-12-13.ewsx"), Items());
        ScheduleFixture.Create(Path.Combine(root, "Special", "Christmas service.ewsx"),
            new FixtureItem(6, "Second placeholder song", [new FixtureSlide([new FixtureText("only line", 4)])], Uid: LegacyFixture.ItemUid(2)));
        File.WriteAllText(Path.Combine(root, "Special", "old.ews"), "old format placeholder");
        File.WriteAllText(Path.Combine(root, "Special", "broken.ewsx"), "not a zip");
        string lib = t.Sub("lib/library.db");
        await LoadBibleAsync(lib);

        ImportResult r = await ImportService.RunAsync(new ImportOptions(root, lib, t.Sub("report.md"), Schedules: root));
        Assert.Equal(2, r.Created);
        ScheduleImportResult s = r.Schedules!;
        Assert.Equal(3, s.Files);
        Assert.Equal(2, s.Services.Count);
        Assert.Single(s.Unreadable);
        Assert.Equal(1, s.OldFormat);
        Assert.Equal(4, s.ItemsSkipped); // video, slide show, live feed, empty presentation
        Assert.Equal(2, s.ItemCounts["song"]);
        Assert.Equal(1, s.ItemCounts["reading"]);
        Assert.Equal(2, s.ItemCounts["image"]);

        using (LibraryDatabase db = await LibraryDatabase.OpenAsync(lib))
        {
            IReadOnlyList<ServiceSummary> list = await db.Services.ListAsync();
            Assert.Equal(2, list.Count);
            ServiceSummary evening = list.Single(x => x.Name == "Evening 2026-12-13");
            Assert.Equal(new DateOnly(2026, 12, 13), evening.Date);
            Service svc = (await db.Services.GetAsync(evening.Id))!;
            long psalm = (await db.Songs.FindIdBySourceKeyAsync("legacy:1"))!.Value;

            var song = Assert.IsType<SongItem>(svc.Items[0]);
            Assert.Equal(psalm, song.SongId);

            var scheduleOnly = Assert.IsType<TextSlidesItem>(svc.Items[1]);
            Assert.Equal("Schedule-only song", scheduleOnly.Title);
            Assert.Equal(["omega one\nomega two", "omega three"], scheduleOnly.Slides);

            var reading = Assert.IsType<BiblePassageItem>(svc.Items[2]);
            Assert.Equal("TST", reading.TranslationId);
            Assert.Equal(new BibleReference(43, 3, 16, 3, 18), reading.Reference);

            var otherReading = Assert.IsType<TextSlidesItem>(svc.Items[3]);
            Assert.Equal(["delta reading text"], otherReading.Slides);

            var welcome = Assert.IsType<TextSlidesItem>(svc.Items[4]);
            Assert.Equal(["Welcome placeholder"], welcome.Slides);
            var poster = Assert.IsType<ImageItem>(svc.Items[5]);
            Assert.Equal("poster.jpg", Path.GetFileName(poster.Path));
            Assert.Equal(JpgBytes, File.ReadAllBytes(poster.Path));
            Assert.StartsWith(Path.Combine(t.Sub("lib"), "media"), poster.Path, StringComparison.Ordinal);
            var notice = Assert.IsType<TextSlidesItem>(svc.Items[6]);
            Assert.Equal(["Notice placeholder"], notice.Slides);
            Assert.Null(welcome.ThemeId);
            Theme background = (await db.Themes.GetAsync(notice.ThemeId!.Value))!;
            Assert.StartsWith(ScheduleImport.BackgroundThemePrefix, background.Name, StringComparison.Ordinal);
            Assert.Equal(JpgBytes, File.ReadAllBytes(background.BackgroundImagePath!));
            var picture = Assert.IsType<ImageItem>(svc.Items[7]);
            Assert.Equal("Background picture", picture.Title);
            Assert.Equal(PngBytes, File.ReadAllBytes(picture.Path));
            Assert.Equal(8, svc.Items.Count);

            // The imported service compiles into slides.
            CompiledService compiled = await db.CompileServiceAsync(svc);
            Assert.Equal(8, compiled.Items.Count);
        }

        string md = File.ReadAllText(t.Sub("report.md"));
        Assert.Contains("## Services", md);
        Assert.Contains("Translation XYZ is not loaded", md);
        Assert.Contains("not in the imported song library", md);
        Assert.Contains("Video items are not supported", md);
        Assert.Contains("broken.ewsx", md);
        Assert.Contains("Pictures that do not fill the slide were left out", md);
        foreach (string lyric in new[] { "omega one", "alpha first line", "gamma sixteen", "delta reading text", "Welcome placeholder" })
        {
            Assert.DoesNotContain(lyric, md, StringComparison.Ordinal);
        }

        // A backup copy is not imported, and a service made by hand with the same name and date is left alone.
        ScheduleFixture.Create(Path.Combine(root, "Archive", "2026-12-13.ewsx"), Items());
        long handMade;
        using (LibraryDatabase db = await LibraryDatabase.OpenAsync(lib))
        {
            handMade = await db.Services.SaveAsync(new Service { Name = "Christmas service", Date = s.Services.Single(x => x.Name == "Christmas service").Date, Items = [] });
        }

        // Running again replaces the services instead of adding them twice.
        ImportResult again = await ImportService.RunAsync(new ImportOptions(root, lib, null, Schedules: root));
        Assert.All(again.Schedules!.Services, x => Assert.False(x.Created));
        using (LibraryDatabase db = await LibraryDatabase.OpenAsync(lib))
        {
            Assert.Equal(3, (await db.Services.ListAsync()).Count);
            Assert.Empty((await db.Services.GetAsync(handMade))!.Items);
            Assert.Single(await db.Themes.ListAsync(), x => x.Name.StartsWith(ScheduleImport.BackgroundThemePrefix, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task DryRunReadsSchedulesButWritesNothing()
    {
        using var t = new TempDir();
        string root = t.Sub("legacy");
        LegacyFixture.Create(Path.Combine(root, "Data"), Songs());
        ScheduleFixture.Create(Path.Combine(root, "s", "2026-01-04 Morning.ewsx"), Items());
        ImportResult r = await ImportService.RunAsync(new ImportOptions(root, null, t.Sub("r.md"), DryRun: true, Schedules: root));
        Assert.Single(r.Schedules!.Services);
        Assert.Equal("2026-01-04 Morning", r.Schedules.Services[0].Name);
        Assert.Equal(new DateOnly(2026, 1, 4), r.Schedules.Services[0].Date);
        Assert.Equal(0, r.Schedules.ImagesCopied);
        Assert.False(Directory.Exists(t.Sub("media")));
        Assert.Contains("Services that would be imported", File.ReadAllText(t.Sub("r.md")));
    }

    [Fact]
    public void ReaderSkipsThemesHiddenBoxesAndNormalisesMediaNames()
    {
        using var t = new TempDir();
        string file = ScheduleFixture.Create(t.Sub("a.ewsx"), Items());
        LegacySchedule s = LegacyScheduleReader.Read(file);
        Assert.Equal(Items().Length, s.Items.Count);
        Assert.DoesNotContain(s.Items, i => i.Title.Contains("placeholder", StringComparison.Ordinal) && i.Type is 11 or 13);
        LegacyScheduleItem song = s.Items[1];
        Assert.Equal(LegacyItemKind.Song, song.Kind);
        Assert.Equal(["omega one\nomega two"], song.Slides[0].Texts);
        LegacyScheduleItem ann = s.Items[4];
        Assert.Equal(["media/poster.jpg", "media/small.png"], ann.Slides[1].Images.Select(i => i.Entry));
        Assert.Empty(s.Items[^1].Slides[0].Texts);
        Assert.Equal(LegacyItemKind.Video, s.Items[6].Kind);
        Assert.Equal(LegacyItemKind.SlideShow, s.Items[7].Kind);
        Assert.Equal(LegacyItemKind.Other, s.Items[8].Kind);
    }

    [Fact]
    public void ReaderRejectsFilesThatAreNotSchedules()
    {
        using var t = new TempDir();
        Directory.CreateDirectory(t.Path);
        File.WriteAllText(t.Sub("x.ewsx"), "nope");
        Assert.ThrowsAny<InvalidDataException>(() => LegacyScheduleReader.Read(t.Sub("x.ewsx")));
    }

    [Theory]
    [InlineData("Johannes 3:16-18 (NBV21)", "Johannes 3:16-18", "NBV21")]
    [InlineData("1 Korintiërs 13 (HSV)", "1 Korintiërs 13", "HSV")]
    [InlineData("Psalm 23", "Psalm 23", null)]
    public void SplitsReadingTitles(string title, string reference, string? translation)
    {
        (string r, string? tr) = LegacyScheduleReader.SplitScriptureTitle(title);
        Assert.Equal(reference, r);
        Assert.Equal(translation, tr);
    }

    [Fact]
    public void NamesAndDatesComeFromFileAndFolders()
    {
        string root = Path.Combine(Path.GetTempPath(), "root");
        Assert.Equal(("Evening 2026-12-13", new DateOnly(2026, 12, 13)), ScheduleImport.NameAndDate(Path.Combine(root, "Evening", "2026-12-13", "2026-12-13.ewsx"), root));
        Assert.Equal(("2024-05-05 Theme", new DateOnly(2024, 5, 5)), ScheduleImport.NameAndDate(Path.Combine(root, "x", "2024-05-05 Theme.ewsx"), root));
        Assert.Equal(("Christmas", new DateOnly(2023, 12, 24)), ScheduleImport.NameAndDate(Path.Combine(root, "2023-12-24 - Night", "Christmas.ewsx"), root));
        // An impossible date is not a date.
        Assert.Equal("Service 2024-30-06", ScheduleImport.NameAndDate(Path.Combine(root, "Service 2024-30-06.ewsx"), root).Name);
    }

    [Fact]
    public void FindsTheNewestDataFolderInAProfileTreeAndSkipsBackups()
    {
        using var t = new TempDir();
        string root = t.Sub("legacy");
        string current = Path.Combine(root, "Profiles", "Team", "v6.1", "Databases", "Data");
        string backup = Path.Combine(root, "Profiles", "Team", "v6.1", "Databases", "Archive", "2020 (v6)");
        string older = Path.Combine(root, "Profiles-old", "Team", "v6.1", "Databases", "Data");
        LegacyFixture.Create(older, [new FixtureSong(1, "Old", ["a"])]);
        LegacyFixture.Create(current, [new FixtureSong(1, "Current", ["a"]), new FixtureSong(2, "Current 2", ["b"])]);
        LegacyFixture.Create(backup, [new FixtureSong(1, "Backup", ["a"])]);
        File.SetLastWriteTimeUtc(Path.Combine(older, "Songs.db"), DateTime.UtcNow.AddYears(-2));
        File.SetLastWriteTimeUtc(Path.Combine(current, "Songs.db"), DateTime.UtcNow.AddDays(-1));
        File.SetLastWriteTimeUtc(Path.Combine(backup, "Songs.db"), DateTime.UtcNow);

        LegacyLibrary lib = LegacyReader.Read(root);
        Assert.Equal(["Current", "Current 2"], lib.Songs.Select(s => s.Title));
        Assert.Equal(Path.GetFullPath(current), lib.DataFolder);
        Assert.Contains(lib.Notes, n => n.Contains("1 other legacy data folder", StringComparison.Ordinal));
        Assert.Equal(LegacyFixture.ItemUid(2), lib.Songs[1].ItemUid);
    }

    [Fact]
    public async Task SmallVendorCodesGiveNoWarning()
    {
        using var t = new TempDir();
        string legacy = LegacyFixture.Create(t.Sub("legacy"), [new FixtureSong(1, "Coded", ["a"], Vendor: 2)]);
        ImportResult r = await ImportService.RunAsync(new ImportOptions(legacy, null, DryRun: true));
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public async Task CliImportsSchedules()
    {
        using var t = new TempDir();
        string root = t.Sub("legacy");
        LegacyFixture.Create(Path.Combine(root, "Data"), Songs());
        ScheduleFixture.Create(Path.Combine(root, "2026-02-01.ewsx"), Items());
        var o = new StringWriter();
        string cwd = Environment.CurrentDirectory;
        int code;
        try
        {
            // A relative media folder is stored as a full path.
            Environment.CurrentDirectory = t.Path;
            code = await ImportCli.RunAsync(["--legacy-data", root, "--library", t.Sub("l.db"), "--schedules", root, "--media-dir", "m"], o, new StringWriter());
        }
        finally
        {
            Environment.CurrentDirectory = cwd;
        }

        Assert.Equal(0, code);
        Assert.Contains("Imported 1 new and replaced 0 services of 1 schedules", o.ToString());
        Assert.True(Directory.EnumerateFiles(t.Sub("m"), "*", SearchOption.AllDirectories).Any());
        using LibraryDatabase db = await LibraryDatabase.OpenAsync(t.Sub("l.db"));
        Service svc = (await db.Services.GetAsync((await db.Services.ListAsync())[0].Id))!;
        Assert.All(svc.Items.OfType<ImageItem>(), i => Assert.True(Path.IsPathFullyQualified(i.Path) && File.Exists(i.Path)));
        Assert.Equal(2, await ImportCli.RunAsync(["--legacy-data", root, "--schedules"], new StringWriter(), new StringWriter()));
    }
}
