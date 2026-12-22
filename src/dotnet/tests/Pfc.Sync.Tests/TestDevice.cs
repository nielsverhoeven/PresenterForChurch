// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using Pfc.Central.Contracts;
using Pfc.Domain;
using Pfc.Storage;
using Pfc.Sync;

namespace Pfc.Sync.Tests;

/// <summary>A computer with its own library, connected to a fake server.</summary>
internal sealed class TestDevice : IAsyncDisposable
{
    private readonly string _dir;

    private TestDevice(string dir, LibraryDatabase db, FakeCentralServer server)
    {
        _dir = dir;
        Db = db;
        Server = server;
        Engine = new SyncEngine(db, (_, _) => server);
    }

    public LibraryDatabase Db { get; }

    public FakeCentralServer Server { get; }

    public SyncEngine Engine { get; }

    public string Folder => _dir;

    public static async Task<TestDevice> CreateAsync(FakeCentralServer server, bool connect = true, bool push = false)
    {
        string dir = Path.Combine(Path.GetTempPath(), "pfc-sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var device = new TestDevice(dir, await LibraryDatabase.OpenAsync(Path.Combine(dir, "library.db")), server);
        if (connect)
        {
            await device.Engine.ConnectAsync("https://central.example.org", "good-code", "Test computer");
        }

        await device.Engine.SetPushAsync(push);
        return device;
    }

    /// <summary>Syncs and requires a clean run.</summary>
    public async Task<SyncReport> SyncAsync()
    {
        SyncReport report = await Engine.SyncAsync();
        Assert.Empty(report.Errors);
        Assert.True(report.Completed);
        return report;
    }

    public async Task<IReadOnlyList<Song>> SongsAsync() => await Db.Songs.GetAllAsync();

    public async Task<Song> SongAsync(string title) => (await Db.Songs.GetAllAsync()).Single(s => s.Title == title);

    public async Task<Theme> ThemeAsync(string name) => (await Db.Themes.ListAsync()).Single(t => t.Name == name);

    public async Task<IReadOnlyList<Service>> ServicesAsync()
    {
        var list = new List<Service>();
        foreach (ServiceSummary s in await Db.Services.ListAsync())
        {
            list.Add((await Db.Services.GetAsync(s.Id))!);
        }

        return list;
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

    // ------------------------------------------------------------------ invented content

    public static SongPayload Song(string title, string line = "placeholder line one") => new()
    {
        Title = title,
        Authors = ["Test Author"],
        Sections = [new SongSection(SectionKind.Verse, 1, [line]), new SongSection(SectionKind.Chorus, 1, ["chorus placeholder"])],
        Arrangements = [new Arrangement("Short", ["V1"])],
    };

    public static ThemePayload Theme(string name, Guid? media = null, string color = "#101010") =>
        ThemePayload.From(Pfc.Domain.Theme.Default with { Name = name, BackgroundColor = color }, media);

    public static MediaPayload Picture(string file = "picture.png") => new() { FileName = file, MediaType = "image" };

    public static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    public static BiblePayload Bible(string id = "TEST") => new(id, "Test Bible", "en", "Invented test data", 2);

    public static byte[] Zefania(string word = "Verse text") => Encoding.UTF8.GetBytes($"""
        <?xml version="1.0" encoding="UTF-8"?>
        <XMLBIBLE biblename="Test Bible">
          <BIBLEBOOK bnumber="43">
            <CHAPTER cnumber="3">
              <VERS vnumber="1">{word} 1</VERS>
              <VERS vnumber="2">{word} 2</VERS>
            </CHAPTER>
          </BIBLEBOOK>
        </XMLBIBLE>
        """);

    public static ServicePayload Service(string name, ServiceStatus status, params ServiceEntry[] entries) =>
        new() { Name = name, Date = new DateOnly(2027, 1, 3), Status = status, Entries = entries };

    public static ServiceEntry SongEntry(Guid song) => new() { Id = "song-" + song.ToString("N"), Kind = ServiceEntryKind.Song, SongId = song };
}
