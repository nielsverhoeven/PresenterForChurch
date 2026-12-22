// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Domain;
using Pfc.Show;
using Pfc.Storage;

namespace Pfc.Desktop.Tests;

/// <summary>A real temporary library, a real <see cref="ShowController"/> and a <see cref="MainViewModel"/> on top (invented placeholder data only).</summary>
public sealed class TestEnv : IAsyncDisposable
{
    private TestEnv(string dir, FakeAppHost host, UiPreferences prefs, MainViewModel main, NoScreenService screens, FakeFilePicker picker)
    {
        Screens = screens;
        Picker = picker;
        Dir = dir;
        Host = host;
        Prefs = prefs;
        Main = main;
    }

    /// <summary>Temp folder.</summary>
    public string Dir { get; }

    /// <summary>The host.</summary>
    public FakeAppHost Host { get; }

    /// <summary>The preferences.</summary>
    public UiPreferences Prefs { get; }

    /// <summary>The main view model.</summary>
    public MainViewModel Main { get; }

    /// <summary>The library.</summary>
    public LibraryDatabase Db => Host.Library;

    /// <summary>The controller.</summary>
    public ShowController Show => Host.Show;

    /// <summary>
    /// The dispatcher of <see cref="Main"/>. A choice that a background refresh also reads goes through it, as in the application,
    /// where both run on the UI thread.
    /// </summary>
    public required IUiDispatcher Ui { get; init; }

    /// <summary>Screens that were asked to open.</summary>
    public NoScreenService Screens { get; }

    /// <summary>The fake picker.</summary>
    public FakeFilePicker Picker { get; }

    /// <summary>Song id of "Placeholder Song One".</summary>
    public long Song1 { get; private set; }

    /// <summary>Song id of "Placeholder Song Two".</summary>
    public long Song2 { get; private set; }

    /// <summary>Creates the environment and initialises the main view model.</summary>
    public static async Task<TestEnv> CreateAsync(bool seed = true, string language = "en", Func<IAppHost, UiPreferences, IScreenService, IFilePicker, MainViewModel>? factory = null)
    {
        Loc.SetLanguage(language);
        string dir = Path.Combine(Path.GetTempPath(), "pfc-desktop-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        LibraryDatabase db = await DesktopBootstrap.OpenLibraryAsync(new DesktopOptions(Path.Combine(dir, "library.db")));
        var show = new ShowController(new ShowOptions(), new LibraryUsageSink(db));
        var host = new FakeAppHost(db, show);
        var prefs = new UiPreferences(db);
        var screens = new NoScreenService();
        var picker = new FakeFilePicker();
        var ui = new ImmediateUiDispatcher();
        MainViewModel main = factory is null
            ? new MainViewModel(host, prefs, ui, screens, picker)
            : factory(host, prefs, screens, picker);
        var env = new TestEnv(dir, host, prefs, main, screens, picker) { Ui = ui };
        if (language != "en")
        {
            await prefs.LoadAsync();
            prefs.Language = language;
            await prefs.FlushAsync();
        }

        if (seed)
        {
            await env.SeedAsync();
        }

        await main.InitializeAsync();
        return env;
    }

    private async Task SeedAsync()
    {
        Song1 = await Db.Songs.SaveAsync(MakeSong("Placeholder Song One", "First line of the slide", "Placeholder", 12));
        Song2 = await Db.Songs.SaveAsync(MakeSong("Placeholder Song Two", "Another invented line", null, null));
        await Db.Songs.SaveAsync(MakeSong("Sample Hymn Three", "A made-up first line", "Hymn", 413));
        using var xml = new MemoryStream(Encoding.UTF8.GetBytes(Zefania));
        await Db.Bibles.ImportZefaniaAsync(xml, "TST", "Test Translation", "en");
        await Db.Settings.SetAsync(SettingKeys.CcliLicenceNumber, "0000000");
    }

    /// <summary>A placeholder song with verse 1, chorus, verse 2 and an ending.</summary>
    public static Song MakeSong(string title, string firstLine, string? songbook, int? number) => new()
    {
        Title = title,
        Authors = ["A. Placeholder"],
        Copyright = "Placeholder Publishing",
        CcliNumber = "1234567",
        Songbook = songbook,
        SongbookNumber = number,
        Language = "en",
        Sections =
        [
            new SongSection(SectionKind.Verse, 1, [firstLine, "second invented line"]),
            new SongSection(SectionKind.Chorus, 1, ["chorus line one", "chorus line two"]),
            new SongSection(SectionKind.Verse, 2, ["verse two line one", "verse two line two"]),
            new SongSection(SectionKind.Bridge, 1, ["bridge line one"]),
        ],
        Arrangements = [new Arrangement("Standard", ["V1", "R", "V2", "R", "B", "R"])],
    };

    /// <summary>Synthetic Zefania XML (no real Bible text).</summary>
    public const string Zefania = """
        <?xml version="1.0" encoding="UTF-8"?>
        <XMLBIBLE biblename="Test Translation" type="x-bible">
          <INFORMATION><title>Test Translation</title><language>ENG</language><rights>Synthetic test data</rights></INFORMATION>
          <BIBLEBOOK bnumber="43" bname="John">
            <CHAPTER cnumber="3">
              <VERS vnumber="16">invented verse sixteen</VERS>
              <VERS vnumber="17">invented verse seventeen</VERS>
              <VERS vnumber="18">invented verse eighteen</VERS>
              <VERS vnumber="19">invented verse nineteen</VERS>
            </CHAPTER>
          </BIBLEBOOK>
        </XMLBIBLE>
        """;

    /// <summary>Adds the usual three items: a song, a passage and a text item; returns their item ids.</summary>
    public async Task<(string Song, string Passage, string Text)> BuildServiceAsync()
    {
        var song = new SongItem(Song1, "Standard");
        var passage = new BiblePassageItem("TST", BibleReference.Parse("Joh 3:16-19"));
        var text = new TextSlidesItem("Welcome", ["Welcome to the service", "Announcements\nThis week"]);
        await Main.Workspace.AddItemAsync(song);
        await Main.Workspace.AddItemAsync(passage);
        await Main.Workspace.AddItemAsync(text);
        return (song.Id, passage.Id, text.Id);
    }

    /// <summary>
    /// Polls until <paramref name="condition"/> holds (async view-model work). The limit is generous: the build machines run the
    /// tests of the whole solution next to each other, and a test that passes does not wait any longer for it.
    /// With a <see cref="TestEnv"/>, use <see cref="WaitForUiAsync"/>: a list may be changing while this one reads it.
    /// </summary>
    public static async Task WaitForAsync(Func<bool> condition, int milliseconds = 30000)
    {
        DateTime end = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (!condition())
        {
            if (DateTime.UtcNow > end)
            {
                throw new TimeoutException("Condition not met in time.");
            }

            await Task.Delay(10);
        }
    }

    /// <summary>As <see cref="WaitForAsync"/>, but never sees a background update that is half done.</summary>
    public Task WaitForUiAsync(Func<bool> condition, int milliseconds = 30000) => WaitForAsync(() =>
    {
        bool met = false;
        Ui.Post(() => met = condition());
        return met;
    }, milliseconds);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await Prefs.FlushAsync();
        Main.Dispose();
        await Host.DisposeAsync();
        Loc.SetLanguage("en");
        try
        {
            Directory.Delete(Dir, true);
        }
        catch (IOException)
        {
            // Temp files are cleaned up by the OS eventually.
        }
    }
}
