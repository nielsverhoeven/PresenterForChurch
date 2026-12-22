// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using Pfc.Central.Contracts;
using Pfc.Central.Services;
using Pfc.Domain;
using Pfc.Storage;
using Pfc.Sync;

namespace Pfc.Central.Tests;

/// <summary>The application's sync engine against the real server, through the real HTTP API (design 08, acceptance).</summary>
public sealed class SyncEndToEndTests : IAsyncLifetime, IDisposable
{
    private const string Actor = CentralFactory.AdminEmail;

    private const string Bible = """
        <?xml version="1.0" encoding="utf-8"?>
        <XMLBIBLE biblename="Placeholder translation">
          <INFORMATION><title>Placeholder translation</title><language>en</language></INFORMATION>
          <BIBLEBOOK bnumber="43" bname="John">
            <CHAPTER cnumber="3">
              <VERS vnumber="16">Verse text 16</VERS>
              <VERS vnumber="17">Verse text 17</VERS>
            </CHAPTER>
          </BIBLEBOOK>
        </XMLBIBLE>
        """;

    // The smallest PNG: one transparent pixel.
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private readonly CentralFactory _server = new();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "pfc-sync-e2e", Guid.NewGuid().ToString("N"));
    private LibraryDatabase _library = null!;
    private SyncEngine _engine = null!;

    private LibraryStore Store => _server.Get<LibraryStore>();

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _library = await LibraryDatabase.OpenAsync(Path.Combine(_folder, "library.db"));
        _engine = new SyncEngine(_library, (url, token) => new CentralClient(_server.CreateClient(), url, token));
    }

    public void Dispose() => _server.Dispose();

    public async Task DisposeAsync()
    {
        _library.Dispose();
        await _server.DisposeAsync();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // A file still held by the pool on Windows; the temp folder is cleaned by the system.
        }
    }

    [Fact]
    public async Task A_library_and_a_ready_service_arrive_in_the_application()
    {
        await SeedAsync();
        await ConnectAsync(canWrite: false);

        SyncReport report = await _engine.SyncAsync();

        Assert.True(report.Completed, string.Join("; ", report.Errors));
        Assert.Empty(report.Errors);
        IReadOnlyList<Song> songs = await _library.Songs.GetAllAsync();
        Assert.Equal(["First invented song", "Second invented song"], songs.Select(s => s.Title).Order());
        Theme theme = Assert.Single(await _library.Themes.ListAsync(), t => t.Name == "Evening look");
        Assert.True(File.Exists(theme.BackgroundImagePath), "The background picture of the theme was not downloaded.");
        Assert.Equal(Png, await File.ReadAllBytesAsync(theme.BackgroundImagePath!));
        Assert.Equal(2, await _library.Bibles.CountVersesAsync("TST"));

        ServiceSummary summary = Assert.Single(await _library.Services.ListAsync());
        Service service = (await _library.Services.GetAsync(summary.Id))!;
        Assert.Equal("Sunday morning", service.Name);
        Assert.Equal(new DateOnly(2027, 1, 10), service.Date);
        Assert.Collection(
            service.Items,
            item => Assert.Equal(songs.Single(s => s.Title == "First invented song").Id, Assert.IsType<SongItem>(item).SongId),
            item => Assert.Equal("John 3:16-17", Assert.IsType<BiblePassageItem>(item).Reference.ToString()),
            item => Assert.Equal(["Welcome"], Assert.IsType<TextSlidesItem>(item).Slides),
            item => Assert.True(File.Exists(Assert.IsType<ImageItem>(item).Path)));
        Assert.All(service.Items, item => Assert.Equal(theme.Id, item.ThemeId));

        // The compiled service is what the show runs on: it must resolve everything locally.
        CompiledService compiled = await _library.CompileServiceAsync(service);
        Assert.Equal(4, compiled.Items.Count);

        // A second run changes nothing and creates nothing.
        SyncReport again = await _engine.SyncAsync();
        Assert.Empty(again.Errors);
        Assert.Equal(2, (await _library.Songs.GetAllAsync()).Count);
        Assert.Single(await _library.Services.ListAsync());
    }

    [Fact]
    public async Task Changes_deletes_and_drafts_on_the_server_follow_in_place()
    {
        Seeded seeded = await SeedAsync();
        await ConnectAsync(canWrite: false);
        await _engine.SyncAsync();
        long localId = (await _library.Songs.GetAllAsync()).Single(s => s.Title == "Second invented song").Id;

        await Store.UpsertAsync(ItemKinds.Song, seeded.SecondSongId, CentralFactory.Song("Second invented song, revised", "A new invented line"), null, Actor);
        SyncReport changed = await _engine.SyncAsync();
        Assert.Empty(changed.Errors);
        Assert.Equal("Second invented song, revised", (await _library.Songs.GetAsync(localId))!.Title);

        await Store.DeleteAsync(seeded.SecondSongId, Actor);
        await Store.UpsertAsync(ItemKinds.Service, seeded.ServiceId, seeded.Service with { Status = ServiceStatus.Draft }, null, Actor);
        SyncReport removed = await _engine.SyncAsync();
        Assert.Empty(removed.Errors);
        Assert.Null(await _library.Songs.GetAsync(localId));
        Assert.Empty(await _library.Services.ListAsync());
    }

    [Fact]
    public async Task A_device_that_may_write_sends_its_songs_and_conflicts_keep_both_texts()
    {
        Seeded seeded = await SeedAsync();
        await ConnectAsync(canWrite: true);
        await _engine.SetPushAsync(true);
        await _engine.SyncAsync();

        // A song made on the device goes up.
        await _library.Songs.SaveAsync(new Song { Title = "Made on the device", Sections = [new SongSection(SectionKind.Verse, 1, ["Invented local line"])] });
        SyncReport pushed = await _engine.SyncAsync();
        Assert.Empty(pushed.Errors);
        PagedList<LibraryEntry> found = await Store.ListAsync(ItemKinds.Song, "Made on the device");
        LibraryEntry central = Assert.Single(found.Items);
        Assert.StartsWith("device:", central.UpdatedBy, StringComparison.Ordinal);

        // Sending it again, and getting our own change back, creates nothing.
        await _engine.SyncAsync();
        Assert.Single((await Store.ListAsync(ItemKinds.Song, "Made on the device")).Items);
        Assert.Single(await _library.Songs.GetAllAsync(), s => s.Title == "Made on the device");

        // Both sides change the same song: the server wins, the local text is kept as a copy.
        Song local = (await _library.Songs.GetAllAsync()).Single(s => s.Title == "First invented song");
        await _library.Songs.SaveAsync(local with { Sections = [new SongSection(SectionKind.Verse, 1, ["Changed on the device"])] });
        await Store.UpsertAsync(ItemKinds.Song, seeded.FirstSongId, CentralFactory.Song("First invented song", "Changed on the server"), null, Actor);
        SyncReport conflict = await _engine.SyncAsync();
        Assert.Empty(conflict.Errors);
        Assert.Single(conflict.Conflicts);
        IReadOnlyList<Song> all = await _library.Songs.GetAllAsync();
        Assert.Equal("Changed on the server", all.Single(s => s.Id == local.Id).FirstLine);
        Assert.Contains(all, s => s.Title == "First invented song (local copy)" && s.FirstLine == "Changed on the device");
        Assert.Equal("Changed on the server", (await Store.GetAsync(seeded.FirstSongId))!.Payload<SongPayload>()!.Sections[0].Lines[0]);
    }

    [Fact]
    public async Task A_revoked_device_is_refused_and_a_read_only_device_sends_nothing()
    {
        await SeedAsync();
        await ConnectAsync(canWrite: false);
        await _engine.SetPushAsync(true);
        await _library.Songs.SaveAsync(new Song { Title = "Stays on the device", Sections = [new SongSection(SectionKind.Verse, 1, ["Invented local line"])] });

        SyncReport report = await _engine.SyncAsync();
        Assert.Empty(report.Errors);
        Assert.Empty((await Store.ListAsync(ItemKinds.Song, "Stays on the device")).Items);

        DeviceService devices = _server.Get<DeviceService>();
        foreach (DeviceInfo device in await devices.ListAsync())
        {
            await devices.RevokeAsync(device.Id, Actor);
        }

        SyncReport refused = await _engine.SyncAsync();
        Assert.False(refused.Completed);
        Assert.NotEmpty(refused.Errors);
    }

    private async Task ConnectAsync(bool canWrite)
    {
        NewEnrolmentCode code = await _server.Get<DeviceService>().CreateEnrolmentCodeAsync(canWrite, Actor);
        await _engine.ConnectAsync("http://localhost/", code.Code, "Test computer");
    }

    private async Task<Seeded> SeedAsync()
    {
        string png = await _server.StoreBlobAsync(Png, "image/png");
        Guid media = (await Store.UpsertAsync(ItemKinds.Media, null, new MediaPayload { FileName = "backdrop.png", MediaType = "image", Width = 1, Height = 1 }, png, Actor)).Item!.Id;
        Guid theme = (await Store.UpsertAsync(ItemKinds.Theme, null, ThemePayload.From(Theme.Default with { Name = "Evening look" }, media), null, Actor)).Item!.Id;
        Guid first = (await Store.UpsertAsync(ItemKinds.Song, null, CentralFactory.Song("First invented song", "An invented first line"), null, Actor)).Item!.Id;
        Guid second = (await Store.UpsertAsync(ItemKinds.Song, null, CentralFactory.Song("Second invented song", "Another invented line"), null, Actor)).Item!.Id;
        string xml = await _server.StoreBlobAsync(Encoding.UTF8.GetBytes(Bible), "application/xml");
        await Store.UpsertAsync(ItemKinds.Bible, null, new BiblePayload("TST", "Placeholder translation", "en", null, 2), xml, Actor);
        var service = new ServicePayload
        {
            Name = "Sunday morning",
            Date = new DateOnly(2027, 1, 10),
            Status = ServiceStatus.Ready,
            DefaultThemeId = theme,
            Entries =
            [
                new ServiceEntry { Kind = ServiceEntryKind.Song, SongId = first },
                new ServiceEntry { Kind = ServiceEntryKind.Bible, TranslationId = "TST", Reference = "John 3:16-17" },
                new ServiceEntry { Kind = ServiceEntryKind.Text, Title = "Welcome", Slides = ["Welcome"] },
                new ServiceEntry { Kind = ServiceEntryKind.Media, MediaId = media, Title = "Backdrop" },
            ],
        };
        Guid serviceId = (await Store.UpsertAsync(ItemKinds.Service, null, service, null, Actor)).Item!.Id;
        return new Seeded(first, second, serviceId, service);
    }

    private sealed record Seeded(Guid FirstSongId, Guid SecondSongId, Guid ServiceId, ServicePayload Service);
}
