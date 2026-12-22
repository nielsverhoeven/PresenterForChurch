// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using Pfc.Domain;
using Pfc.Import;
using Pfc.Storage;

namespace Pfc.Import.Tests;

/// <summary>SongSelect downloads, with invented placeholder text only (no real lyrics, numbers or names).</summary>
public class SongSelectTests
{
    private const string LyricsText = """
        Placeholder Song Title

        Verse 1
        first placeholder line
        second placeholder line

        Chorus
        chorus placeholder line

        Verse 2
        third placeholder line

        Interlude
        spoken placeholder line

        Bridge
        bridge placeholder line

        A. Writer | B. Composer
        CCLI Song # 9999001
        © 2001 Example Publishing (Admin. by Example Admin)
        For use solely with the SongSelect® Terms of Use. All rights reserved. www.ccli.com
        CCLI License # 123456
        """;

    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pfc-songselect-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Reads_the_lyrics_download()
    {
        Assert.True(SongSelectFile.TryParse(LyricsText, "Placeholder Song Title-lyrics.txt", out SongSelectSong? parsed));
        Song song = parsed!.Song;
        Assert.Equal(SongSelectFormat.LyricsText, parsed.Format);
        Assert.Equal("Placeholder Song Title", song.Title);
        Assert.Equal(["A. Writer", "B. Composer"], song.Authors);
        Assert.Equal("9999001", song.CcliNumber);
        Assert.Equal("ccli:9999001", song.SourceKey);
        Assert.Equal("2001 Example Publishing (Admin. by Example Admin)", song.Copyright);
        Assert.Equal(["V1", "R", "V2", "Interlude", "B"], song.Sections.Select(s => s.Label));
        Assert.Equal(["first placeholder line", "second placeholder line"], song.Sections[0].Lines);
        // Nothing of the footer ends up in the text, and the licence number is not taken for the song number.
        Assert.DoesNotContain(song.Sections.SelectMany(s => s.Lines), l => l.Contains("CCLI", StringComparison.OrdinalIgnoreCase) || l.Contains("Writer", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("CCLI Song Number 9999002")]
    [InlineData("CCLI-liednummer 9999002")]
    [InlineData("CCLI Song No. 9999002")]
    [InlineData("CCLI Song #9999002")]
    public void Reads_the_song_number_in_several_wordings(string line)
    {
        string text = $"Another Placeholder\n\nVerse 1\nplaceholder line\n\nC. Author\n{line}\n© Example Music\nCCLI-licentienummer 123456\n";
        Assert.True(SongSelectFile.TryParse(text, null, out SongSelectSong? parsed));
        Assert.Equal("9999002", parsed!.Song.CcliNumber);
        Assert.Equal(["C. Author"], parsed.Song.Authors);
        Assert.Equal("Example Music", parsed.Song.Copyright);
        Assert.Single(parsed.Song.Sections);
    }

    [Theory]
    [InlineData("CCLI-Liedlizenznummer: 123456")]
    [InlineData("CCLI Licence No. 123456")]
    [InlineData("CCLI-licentienummer 123456")]
    public void A_licence_line_is_never_the_song_number(string licence)
    {
        string text = $"Another Placeholder\n\nVerse 1\nplaceholder line\n\nC. Author\nCCLI-Liednummer 9999002\n© Example Music\n{licence}\n";
        Assert.True(SongSelectFile.TryParse(text, null, out SongSelectSong? parsed));
        Assert.Equal("9999002", parsed!.Song.CcliNumber);
        Assert.Equal(["C. Author"], parsed.Song.Authors);
        Assert.Single(parsed.Song.Sections);
    }

    [Fact]
    public void Authors_below_the_song_number_leave_the_last_line_of_text_alone()
    {
        const string text = "Placeholder Three\n\nVerse 1\nline one\n\nChorus\nonly chorus line\n\nCCLI Song # 9999005\nD. Author | E. Author\nCopyright © 2005 Example Music\n";
        Assert.True(SongSelectFile.TryParse(text, null, out SongSelectSong? parsed));
        Assert.Equal(["D. Author", "E. Author"], parsed!.Song.Authors);
        Assert.Equal(["only chorus line"], parsed.Song.Sections[1].Lines);
        Assert.Equal("2005 Example Music", parsed.Song.Copyright);
    }

    [Fact]
    public void Stanzas_repeats_and_label_variants_become_the_right_sections()
    {
        const string text = "Placeholder Four\n\nVerse 1a\nline one\n\nline two, second stanza\n\nChorus\nchorus line\n\nStrophe 2\nline three\n\nChorus\nchorus line\n\n" +
            "Public domain is a phrase in this line\n\nCCLI Song # 9999006\n";
        Assert.True(SongSelectFile.TryParse(text, null, out SongSelectSong? parsed));
        Assert.Equal(["V1", "R", "V2"], parsed!.Song.Sections.Select(s => s.Label));
        Assert.Equal(["line one", "line two, second stanza"], parsed.Song.Sections[0].Lines);
        Assert.Equal(["line three", "Public domain is a phrase in this line"], parsed.Song.Sections[2].Lines);
        Assert.Null(parsed.Song.Copyright);
    }

    [Fact]
    public void A_line_with_a_long_run_of_spaces_is_parsed_quickly()
    {
        string text = "Placeholder Five\n\nTag" + new string(' ', 4000) + "value\nline\n\nCCLI Song # 9999007\n";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(SongSelectFile.TryParse(text, null, out SongSelectSong? parsed));
        Assert.True(LyricsParser.Parse(text).Sections.Count > 0);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
        Assert.Equal("9999007", parsed!.Song.CcliNumber);
    }

    [Fact]
    public void Chordpro_keeps_the_last_line_and_reads_bracket_headings()
    {
        const string pro = "{title: Chord Placeholder Two}\n{artist: A. Writer}\n\n[Verse 1]\n[D]first line\n\n[Chorus]\n[G]last line\nCCLI Song # 9999008\n";
        Assert.True(SongSelectFile.TryParse(pro, "song.pro", out SongSelectSong? parsed));
        Assert.Equal(["A. Writer"], parsed!.Song.Authors);
        Assert.Equal(["V1", "R"], parsed.Song.Sections.Select(s => s.Label));
        Assert.Equal(["last line"], parsed.Song.Sections[1].Lines);
    }

    [Fact]
    public void Text_without_a_song_number_is_a_song_without_source_key()
    {
        Assert.True(SongSelectFile.TryParse("Loose Text\n\nline one\nline two\n\nline three\n", null, out SongSelectSong? parsed));
        Assert.False(parsed!.HasCcliNumber);
        Assert.Null(parsed.Song.SourceKey);
        Assert.Equal(["V1", "V2"], parsed.Song.Sections.Select(s => s.Label));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n\n")]
    [InlineData("Only a title")]
    public void Rejects_what_is_not_a_song(string text) => Assert.False(SongSelectFile.TryParse(text, null, out _));

    [Fact]
    public void Reads_the_usr_file()
    {
        const string usr = "[File]\nType=SongSelect Import File\nVersion=3.0\n[S A9999003]\nTitle=Usr Placeholder\nAuthor=A. Writer | B. Composer\n" +
            "Copyright=2002 Example Publishing\nAdmin=Example Admin\nThemes=Theme One/tTheme Two\nKeys=G\n" +
            "Fields=Verse 1/tChorus 1/tVerse 2\nWords=line a/nline b/n/tchorus line/n/tline c/n\n";
        Assert.True(SongSelectFile.TryParse(usr, "song.usr", out SongSelectSong? parsed));
        Assert.Equal(SongSelectFormat.Usr, parsed!.Format);
        Assert.Equal("Usr Placeholder", parsed.Song.Title);
        Assert.Equal("9999003", parsed.Song.CcliNumber);
        Assert.Equal(["A. Writer", "B. Composer"], parsed.Song.Authors);
        Assert.Equal("2002 Example Publishing (Admin. Example Admin)", parsed.Song.Copyright);
        Assert.Equal("G", parsed.Key);
        Assert.Equal(["Theme One", "Theme Two"], parsed.Themes);
        Assert.Equal(["V1", "R", "V2"], parsed.Song.Sections.Select(s => s.Label));
        Assert.Equal(["line a", "line b"], parsed.Song.Sections[0].Lines);
    }

    [Fact]
    public void Reads_a_chordpro_file_without_the_chords()
    {
        const string pro = "{title: Chord Placeholder}\n{artist: A. Writer, B. Composer}\n{key: D}\n{tempo: 72}\n{ccli: 9999004}\n{copyright: 2003 Example Publishing}\n\n" +
            "{comment: Intro}\n[D] [G] [A]\n\n{comment: Verse 1}\n[D]first [G]placeholder line\nse[A]cond line\n\n{start_of_chorus}\n[G]chorus [D]line\n{end_of_chorus}\n\n" +
            "CCLI Song # 9999004\n© 2003 Example Publishing\nFor use solely with the SongSelect Terms of Use.\n";
        Assert.True(SongSelectFile.TryParse(pro, "song.chordpro", out SongSelectSong? parsed));
        Assert.Equal(SongSelectFormat.ChordPro, parsed!.Format);
        Assert.Equal("Chord Placeholder", parsed.Song.Title);
        Assert.Equal("9999004", parsed.Song.CcliNumber);
        Assert.Equal(["A. Writer", "B. Composer"], parsed.Song.Authors);
        Assert.Equal("2003 Example Publishing", parsed.Song.Copyright);
        Assert.Equal("D", parsed.Key);
        Assert.Equal("72", parsed.Tempo);
        Assert.Equal(["V1", "R"], parsed.Song.Sections.Select(s => s.Label));
        Assert.Equal(["first placeholder line", "second line"], parsed.Song.Sections[0].Lines);
    }

    [Fact]
    public void Decodes_utf8_utf16_and_latin1()
    {
        Assert.Equal("é", SongSelectFile.Decode([0xEF, 0xBB, 0xBF, 0xC3, 0xA9]));
        Assert.Equal("é", SongSelectFile.Decode(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("é")).ToArray()));
        Assert.Equal("é", SongSelectFile.Decode([0xE9]));
    }

    [Fact]
    public async Task Import_adds_a_song_and_a_second_import_replaces_it_keeping_what_the_user_set()
    {
        string dir = TempDir();
        try
        {
            using LibraryDatabase db = await LibraryDatabase.OpenAsync(Path.Combine(dir, "library.db"));
            Assert.True(SongSelectFile.TryParse(LyricsText, null, out SongSelectSong? parsed));
            Assert.Null(await SongSelectImporter.FindExistingAsync(db, parsed!.Song));

            SongSelectImportResult first = await SongSelectImporter.ImportAsync(db, parsed.Song);
            Assert.True(first.Created);
            Assert.Equal(first.SongId, await SongSelectImporter.FindExistingAsync(db, parsed.Song));

            // The user gives the song a songbook number and two arrangements; one of them uses a section the new text lacks.
            Song stored = (await db.Songs.GetAsync(first.SongId))!;
            await db.Songs.SaveAsync(stored with
            {
                Songbook = "Placeholder Book",
                SongbookNumber = 12,
                Language = "en",
                Arrangements = [new Arrangement("Short", ["V1", "R"]), new Arrangement("Long", ["V1", "R", "E"])],
                DefaultArrangement = "Short",
            });

            string changed = LyricsText.Replace("first placeholder line", "changed placeholder line", StringComparison.Ordinal);
            Assert.True(SongSelectFile.TryParse(changed, null, out SongSelectSong? again));
            SongSelectImportResult second = await SongSelectImporter.ImportAsync(db, again!.Song, first.SongId);
            Assert.False(second.Created);
            Assert.Equal(first.SongId, second.SongId);
            Assert.Equal(1, await db.Songs.CountAsync());

            Song result = (await db.Songs.GetAsync(first.SongId))!;
            Assert.Equal("changed placeholder line", result.Sections[0].Lines[0]);
            Assert.Equal("Placeholder Book", result.Songbook);
            Assert.Equal(12, result.SongbookNumber);
            Assert.Equal("en", result.Language);
            Assert.Equal(["Short"], result.Arrangements.Select(a => a.Name));
            Assert.Equal("Short", result.DefaultArrangement);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task A_song_from_another_origin_with_the_same_number_is_found_and_keeps_its_origin()
    {
        string dir = TempDir();
        try
        {
            using LibraryDatabase db = await LibraryDatabase.OpenAsync(Path.Combine(dir, "library.db"));
            long legacy = await db.Songs.SaveAsync(new Song
            {
                Title = "Old Placeholder",
                CcliNumber = "9999001",
                SourceKey = "legacy:7",
                Sections = [new SongSection(SectionKind.Verse, 1, ["old line"])],
            });
            Assert.True(SongSelectFile.TryParse(LyricsText, null, out SongSelectSong? parsed));
            Assert.Equal(legacy, await SongSelectImporter.FindExistingAsync(db, parsed!.Song));

            // Importing as a new song next to it must not overwrite it.
            SongSelectImportResult added = await SongSelectImporter.ImportAsync(db, parsed.Song);
            Assert.True(added.Created);
            Assert.NotEqual(legacy, added.SongId);
            Assert.Equal("old line", (await db.Songs.GetAsync(legacy))!.Sections[0].Lines[0]);

            SongSelectImportResult replaced = await SongSelectImporter.ImportAsync(db, parsed.Song, legacy);
            Song result = (await db.Songs.GetAsync(replaced.SongId))!;
            Assert.Equal(legacy, result.Id);
            Assert.Equal("legacy:7", result.SourceKey);
            Assert.Equal("Placeholder Song Title", result.Title);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task The_watcher_reports_a_new_download_and_ignores_other_files()
    {
        string dir = TempDir();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "older.txt"), LyricsText);

            using var watcher = new SongSelectDownloadWatcher(dir);
            var found = new List<SongSelectDownload>();
            var first = new TaskCompletionSource<SongSelectDownload>(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.Found += d =>
            {
                lock (found)
                {
                    found.Add(d);
                }

                first.TrySetResult(d);
            };
            Assert.True(watcher.Start());

            await File.WriteAllTextAsync(Path.Combine(dir, "notes.txt"), "shopping list\n\nbread\nmilk\n");
            await File.WriteAllTextAsync(Path.Combine(dir, "picture.png"), LyricsText);
            // A browser writes under a temporary name and renames when the download is complete.
            string partial = Path.Combine(dir, "song.txt.crdownload");
            await File.WriteAllTextAsync(partial, LyricsText);
            File.Move(partial, Path.Combine(dir, "song.txt"));
            // A download may carry the server's date; it is new all the same.
            File.SetLastWriteTimeUtc(Path.Combine(dir, "song.txt"), DateTime.UtcNow.AddDays(-3));

            // File events can be slow or missing on some file systems; the scan is the fallback the screen offers too.
            try
            {
                await first.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException)
            {
                await watcher.ScanAsync();
            }

            SongSelectDownload hit = await first.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("song.txt", Path.GetFileName(hit.Path));
            Assert.Equal("9999001", hit.Song.Song.CcliNumber);

            await watcher.ScanAsync();
            lock (found)
            {
                Assert.Single(found);
            }
        }
        finally
        {
            await DeleteFolderAsync(dir);
        }
    }

    [Fact]
    public async Task The_watcher_reports_a_download_again_only_when_its_content_changes()
    {
        string dir = Directory.CreateTempSubdirectory("pfc-songselect-").FullName;
        try
        {
            using var watcher = new SongSelectDownloadWatcher(dir);
            int found = 0;
            watcher.Found += _ => Interlocked.Increment(ref found);
            Assert.True(watcher.Start());

            string path = Path.Combine(dir, "song.txt");
            await File.WriteAllTextAsync(path, LyricsText);
            await watcher.ScanAsync();
            // A browser gives the finished file the server's date.
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-3));
            await watcher.ScanAsync();
            await Task.Delay(500); // the events of the file system come later than the scan
            Assert.Equal(1, Volatile.Read(ref found));

            await File.WriteAllTextAsync(path, LyricsText.Replace("Placeholder Song Title", "Another Placeholder Title", StringComparison.Ordinal));
            await watcher.ScanAsync();
            Assert.Equal(2, Volatile.Read(ref found));
        }
        finally
        {
            await DeleteFolderAsync(dir);
        }
    }

    [Fact]
    public async Task A_missing_folder_is_not_watched_and_looking_again_does_not_throw()
    {
        using var watcher = new SongSelectDownloadWatcher(Path.Combine(Path.GetTempPath(), "pfc-none-" + Guid.NewGuid().ToString("N")));
        Assert.False(watcher.Start());
        Assert.False(watcher.IsWatching);
        Assert.False(await watcher.ScanAsync());

        // Disposing twice (here and at the end of the test) is harmless, and so is looking again afterwards.
        watcher.Dispose();
        Assert.False(await watcher.ScanAsync());
    }

    /// <summary>Deletes a watched folder. The watcher may still be reading a file when it is disposed, which locks the file on Windows.</summary>
    private static async Task DeleteFolderAsync(string dir)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(dir, true);
                return;
            }
            catch (Exception ex) when (attempt < 50 && (ex is IOException or UnauthorizedAccessException))
            {
                await Task.Delay(100);
            }
        }
    }
}
