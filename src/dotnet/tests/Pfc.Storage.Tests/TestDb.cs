// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Storage.Tests;

internal sealed class TestDb : IAsyncDisposable
{
    private readonly string _dir;

    private TestDb(string dir, LibraryDatabase db)
    {
        _dir = dir;
        Db = db;
    }

    public LibraryDatabase Db { get; }

    public string Path => Db.Path;

    public static async Task<TestDb> CreateAsync(TimeProvider? time = null)
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pfc-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return new TestDb(dir, await LibraryDatabase.OpenAsync(System.IO.Path.Combine(dir, "library.db"), time));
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

    public static Song Song(string title, string firstLine = "first placeholder line", string? songbook = null, int? number = null, string? ccli = null, string? source = null) => new()
    {
        Title = title,
        Authors = ["Test Author"],
        Copyright = "Test Publisher",
        CcliNumber = ccli,
        Songbook = songbook,
        SongbookNumber = number,
        SourceKey = source,
        Sections =
        [
            new SongSection(SectionKind.Verse, 1, [firstLine, "second placeholder line"]),
            new SongSection(SectionKind.Chorus, 1, ["chorus placeholder"]),
        ],
        Arrangements = [new Arrangement("Live", ["V1", "R", "R"])],
        DefaultArrangement = "Live",
    };

    public static string Zefania(string title = "Test Bible", string lang = "ENG") => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <XMLBIBLE biblename="{title}" type="x-bible">
          <INFORMATION><title>{title}</title><language>{lang}</language><rights>Synthetic test data</rights></INFORMATION>
          <BIBLEBOOK bnumber="1" bname="Genesis">
            <CHAPTER cnumber="1">
              <VERS vnumber="1">alpha one</VERS>
              <VERS vnumber="2">alpha two <NOTE>ignored note</NOTE>with <STYLE css="x">styled</STYLE> text</VERS>
              <VERS vnumber="3">alpha three</VERS>
            </CHAPTER>
            <CHAPTER cnumber="2">
              <VERS vnumber="1">beta one</VERS>
              <VERS vnumber="2">beta two</VERS>
              <VERS vnumber="3">beta three</VERS>
            </CHAPTER>
          </BIBLEBOOK>
          <BIBLEBOOK bnumber="43" bname="John">
            <CHAPTER cnumber="3">
              <VERS vnumber="16">gamma sixteen</VERS>
              <VERS vnumber="17">gamma seventeen</VERS>
              <VERS vnumber="18">gamma eighteen</VERS>
            </CHAPTER>
          </BIBLEBOOK>
        </XMLBIBLE>
        """;
}
