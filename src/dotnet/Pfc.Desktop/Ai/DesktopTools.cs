// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;
using Pfc.Show;
using Pfc.Storage;

namespace Pfc.Desktop.Ai;

/// <summary>
/// What an AI tool can do. Everything goes the way the operator's own actions go: services through <see cref="ServiceWorkspace"/>,
/// songs through the guard of the sync, live actions through <see cref="ShowController"/> (G-6). Two rules on top:
/// <list type="bullet">
/// <item>what is on the screens changes only with live control on (<c>ai.live_control</c>);</item>
/// <item>without it, the open service is left alone while something is on the screens, so that nothing changes under the hands of
/// the operator during a service.</item>
/// </list>
/// There is no tool that deletes a song or a service. This file holds the reading tools and the shared parts;
/// <c>DesktopTools.Prepare.cs</c> and <c>DesktopTools.Live.cs</c> hold the others.
/// </summary>
public sealed partial class DesktopTools
{
    private const int MaxVerses = 200;

    private readonly IAppHost _host;
    private readonly ServiceWorkspace _workspace;
    private readonly Func<bool> _liveControl;
    private readonly Func<Task> _songSaved;

    /// <summary>Creates the tools.</summary>
    /// <param name="host">The application.</param>
    /// <param name="workspace">The open service.</param>
    /// <param name="liveControl">True while the operator allows live control.</param>
    /// <param name="songSaved">Called after a song was saved: the open service and the lists follow.</param>
    public DesktopTools(IAppHost host, ServiceWorkspace workspace, Func<bool> liveControl, Func<Task> songSaved)
    {
        _host = host;
        _workspace = workspace;
        _liveControl = liveControl;
        _songSaved = songSaved;
    }

    private LibraryDatabase Db => _host.Library;

    // ------------------------------------------------------------------ results

    /// <summary>A slide on the screens or about to be.</summary>
    public sealed record SlideInfo(string ItemId, string ItemTitle, int SlideNumber, int SlideCount, string Label, string Text);

    /// <summary>The state of the application.</summary>
    public sealed record StatusInfo(
        long Seq, bool LiveControlAllowed, bool OnScreen, long? OpenServiceId, string? OpenServiceName, SlideInfo? Live, SlideInfo? Next,
        bool Blank, bool Logo, LowerThirdContent? LowerThird, AnnouncementContent? Announcement, string? Message, string? StageMessage,
        IReadOnlyList<OutputStatus> Outputs);

    /// <summary>One output.</summary>
    public sealed record OutputStatus(string Name, OutputState State, string? Message);

    /// <summary>A song in a list.</summary>
    public sealed record SongHit(long SongId, string Title, string? Songbook, int? SongbookNumber, string? FirstLine);

    /// <summary>A song with its text.</summary>
    public sealed record SongInfo(
        long SongId, string Title, IReadOnlyList<string> Authors, string? Copyright, string? CcliNumber, string? Songbook, int? SongbookNumber,
        string? Language, string Lyrics, IReadOnlyList<Arrangement> Arrangements, string? DefaultArrangement);

    /// <summary>A Bible translation.</summary>
    public sealed record BibleInfo(string TranslationId, string Name, string Language, string? LicenceNote);

    /// <summary>A verse.</summary>
    public sealed record VerseInfo(int Chapter, int Verse, string Text);

    /// <summary>A passage.</summary>
    public sealed record PassageInfo(string TranslationId, string Reference, IReadOnlyList<VerseInfo> Verses, string? Note);

    /// <summary>A theme.</summary>
    public sealed record ThemeInfo(long ThemeId, string Name, ThemeKind Kind, bool IsDefault, IReadOnlyList<ThemeKind>? DefaultFor);

    /// <summary>A service in a list.</summary>
    public sealed record ServiceHit(long ServiceId, string Name, DateOnly Date, int ItemCount, bool IsOpen);

    /// <summary>A service with its items.</summary>
    public sealed record ServiceInfo(long ServiceId, string Name, DateOnly Date, bool IsOpen, IReadOnlyList<ItemInfo> Items);

    /// <summary>An item of a service.</summary>
    public sealed record ItemInfo(
        int Position, string ItemId, string Kind, string Title, long? SongId, string? Arrangement, string? TranslationId, string? Reference,
        long? ThemeId, int SlideCount, IReadOnlyList<SlideText>? Slides, string? Problem);

    /// <summary>A slide of an item.</summary>
    public sealed record SlideText(int SlideNumber, string Label, string Text);

    // ------------------------------------------------------------------ reading

    /// <summary>State.</summary>
    [McpServerTool(Name = "desktop_get_status", Title = "Look at what is on the screens", ReadOnly = true, OpenWorld = false)]
    [Description("What is on the screens now, which slide comes next, which service is open, the state of the outputs, and whether you are allowed to change what is on the screens (liveControlAllowed).")]
    public StatusInfo GetStatus() => Status();

    /// <summary>Songs.</summary>
    [McpServerTool(Name = "desktop_search_songs", Title = "Search songs", ReadOnly = true, OpenWorld = false)]
    [Description("Searches the song library by words from the title or lyrics, or by songbook number. An empty search lists songs by title.")]
    public async Task<IReadOnlyList<SongHit>> SearchSongs(
        [Description("Words from the title or the lyrics, or a songbook name with a number.")] string search = "",
        [Description("The most songs to return, 1 to 100.")] int limit = 20,
        CancellationToken cancellationToken = default)
    {
        int take = Math.Clamp(limit, 1, 100);
        IReadOnlyList<SongSummary> hits = string.IsNullOrWhiteSpace(search)
            ? await Db.Songs.ListAsync(0, take, cancellationToken).ConfigureAwait(false)
            : await Db.Songs.SearchAsync(search, take, cancellationToken).ConfigureAwait(false);
        return [.. hits.Select(h => new SongHit(h.Id, h.Title, h.Songbook, h.SongbookNumber, h.FirstLine))];
    }

    /// <summary>A song.</summary>
    [McpServerTool(Name = "desktop_get_song", Title = "Read a song", ReadOnly = true, OpenWorld = false)]
    [Description("One song with its full lyrics (sections under headings such as \"Verse 1\" and \"Chorus\", in the language of the application) and its arrangements.")]
    public async Task<SongInfo> GetSong([Description("Id from desktop_search_songs.")] long songId, CancellationToken cancellationToken = default) =>
        Info(await SongAsync(songId, cancellationToken).ConfigureAwait(false));

    /// <summary>Bibles.</summary>
    [McpServerTool(Name = "desktop_list_bibles", Title = "List Bible translations", ReadOnly = true, OpenWorld = false)]
    [Description("The Bible translations in the library.")]
    public async Task<IReadOnlyList<BibleInfo>> ListBibles(CancellationToken cancellationToken = default) =>
        [.. (await Db.Bibles.ListAsync(cancellationToken).ConfigureAwait(false)).Select(b => new BibleInfo(b.TranslationId, b.Name, b.Language, b.LicenceNote))];

    /// <summary>A passage.</summary>
    [McpServerTool(Name = "desktop_read_bible", Title = "Read a Bible passage", ReadOnly = true, OpenWorld = false)]
    [Description("The text of a Bible passage from a translation in the library, 200 verses at most.")]
    public async Task<PassageInfo> ReadBible(
        [Description("Such as \"John 3:16-21\", \"Psalm 23\" or \"Genesis 1:1-2:3\".")] string reference,
        [Description("Id from desktop_list_bibles. May be left out when the library has one translation.")] string? translationId = null,
        CancellationToken cancellationToken = default)
    {
        BiblePassage passage = await PassageAsync(translationId, reference, cancellationToken).ConfigureAwait(false);
        return new PassageInfo(
            passage.Bible.TranslationId,
            passage.Reference.ToString(),
            [.. passage.Verses.Take(MaxVerses).Select(v => new VerseInfo(v.Chapter, v.Verse, v.Text))],
            passage.Verses.Count > MaxVerses ? $"The first {MaxVerses} of {passage.Verses.Count} verses; ask for a shorter passage for the rest." : null);
    }

    /// <summary>Themes.</summary>
    [McpServerTool(Name = "desktop_list_themes", Title = "List themes", ReadOnly = true, OpenWorld = false)]
    [Description("The themes (how slides look). An item without a theme of its own follows the default for its kind.")]
    public async Task<IReadOnlyList<ThemeInfo>> ListThemes(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<Theme> all = await Db.Themes.ListAsync(cancellationToken).ConfigureAwait(false);
        long standard = (await Db.Themes.GetDefaultAsync(cancellationToken).ConfigureAwait(false)).Id;
        IReadOnlyDictionary<ThemeKind, long> kinds = await Db.Themes.GetKindDefaultsAsync(cancellationToken).ConfigureAwait(false);
        return [.. all.Select(t =>
        {
            ThemeKind[] defaultFor = [.. kinds.Where(k => k.Value == t.Id).Select(k => k.Key)];
            return new ThemeInfo(t.Id, t.Name, t.Kind, t.Id == standard, defaultFor.Length > 0 ? defaultFor : null);
        })];
    }

    /// <summary>Services.</summary>
    [McpServerTool(Name = "desktop_list_services", Title = "List services", ReadOnly = true, OpenWorld = false)]
    [Description("The services in the library, newest first.")]
    public async Task<IReadOnlyList<ServiceHit>> ListServices(
        [Description("Words from the name; empty for all.")] string search = "",
        [Description("The most services to return, 1 to 100.")] int limit = 20,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ServiceSummary> all = await _workspace.ListAsync(cancellationToken).ConfigureAwait(false);
        long? open = _workspace.Current?.Id;
        return [.. all
            .Where(s => string.IsNullOrWhiteSpace(search) || s.Name.Contains(search.Trim(), StringComparison.CurrentCultureIgnoreCase))
            .Take(Math.Clamp(limit, 1, 100))
            .Select(s => new ServiceHit(s.Id, s.Name, s.Date, s.ItemCount, s.Id == open))];
    }

    /// <summary>A service.</summary>
    [McpServerTool(Name = "desktop_get_service", Title = "Read a service", ReadOnly = true, OpenWorld = false)]
    [Description("One service with its items in order. Ask for the slides when you need their numbers or text.")]
    public async Task<ServiceInfo> GetService(
        [Description("Id from desktop_list_services; leave out for the service that is open.")] long? serviceId = null,
        [Description("True to get the text of every slide too.")] bool includeSlides = false,
        CancellationToken cancellationToken = default) =>
        await InfoAsync(await ServiceAsync(serviceId, cancellationToken).ConfigureAwait(false), includeSlides, cancellationToken).ConfigureAwait(false);

    /// <summary>A picture.</summary>
    [McpServerTool(Name = "desktop_get_picture", Title = "See the picture of an output", ReadOnly = true, OpenWorld = false)]
    [Description("A small picture of what an output shows now: audience (the screen in the room), stream (for the live stream) or stage (for the people on stage).")]
    public CallToolResult GetPicture([Description("Which output.")] PreviewProfile output = PreviewProfile.Audience) =>
        AiPicture.Png(_host.Preview, output) is { } png
            ? new CallToolResult { Content = [ImageContentBlock.FromBytes(png, "image/png")] }
            : throw new McpException("This output has no picture now. desktop_get_status tells what is on the screens in words.");

    // ------------------------------------------------------------------ shared

    // By the names the user sees, in the language of the interface.
    private static string LiveSetting => $"\"{Loc.Get("Settings.Row.AiLive")}\" in the settings, page \"{Loc.Get("Settings.Page.Ai")}\"";

    private bool OnScreen => _host.Show.State is
        { Live: not null } or { LiveTheme: not null } or { LowerThird: not null } or { Announcement: not null } or { Message: not null } or { Blank: true } or { Logo: true };

    private StatusInfo Status()
    {
        ShowState s = _host.Show.State;
        return new StatusInfo(
            s.Seq, _liveControl(), OnScreen, s.Service?.ServiceId, s.Service?.Name, Info(s.Live), Info(s.Next), s.Blank, s.Logo, s.LowerThird,
            s.Announcement, s.Message, s.StageMessage, [.. _host.Outputs.Outputs.Select(o => new OutputStatus(o.Name, o.State, o.Message))]);
    }

    private static SlideInfo? Info(SlideRef? s) =>
        s is null ? null : new SlideInfo(s.ItemId, s.ItemTitle, s.Index + 1, s.Count, s.Label, s.Text);

    private static SongInfo Info(Song s) => new(
        s.Id, s.Title, s.Authors, s.Copyright, s.CcliNumber, s.Songbook, s.SongbookNumber, s.Language,
        ViewModels.SongLyrics.Format(s.Sections.Select(x => (x.Kind, x.Number, x.CustomName, string.Join('\n', x.Lines))), out _).TrimEnd('\n'),
        s.Arrangements, s.DefaultArrangement);

    private async Task<ServiceInfo> InfoAsync(Service service, bool slides, CancellationToken ct)
    {
        CompiledService compiled = await Db.CompileServiceAsync(service, ct).ConfigureAwait(false);
        return new ServiceInfo(
            service.Id, service.Name, service.Date, _workspace.Current?.Id == service.Id,
            [.. service.Items.Zip(compiled.Items, (item, c) => (item, c)).Select((x, i) => Info(i + 1, x.item, x.c, slides))]);
    }

    private static ItemInfo Info(int position, ServiceItem item, CompiledServiceItem compiled, bool slides) => new(
        position,
        item.Id,
        item switch { SongItem => "song", BiblePassageItem => "bible", TextSlidesItem => "text", _ => "image" },
        compiled.Title,
        (item as SongItem)?.SongId,
        (item as SongItem)?.Arrangement,
        (item as BiblePassageItem)?.TranslationId,
        (item as BiblePassageItem)?.Reference.ToString(),
        item.ThemeId,
        compiled.Slides.Count,
        slides ? [.. compiled.Slides.Select((s, i) => new SlideText(i + 1, s.Label, s.Text))] : null,
        compiled.Problem);

    private async Task<Song> SongAsync(long id, CancellationToken ct) =>
        await Db.Songs.GetAsync(id, ct).ConfigureAwait(false)
        ?? throw new McpException($"There is no song with id {id}. Look it up with desktop_search_songs.");

    private async Task<Service> ServiceAsync(long? id, CancellationToken ct)
    {
        Service? open = _workspace.Current;
        if (id is null || id == open?.Id)
        {
            return open ?? throw new McpException("No service is open. Give a serviceId from desktop_list_services, or open one with desktop_open_service.");
        }

        return await Db.Services.GetAsync(id.Value, ct).ConfigureAwait(false)
            ?? throw new McpException($"There is no service with id {id}. Look it up with desktop_list_services.");
    }

    private async Task<BiblePassage> PassageAsync(string? translationId, string reference, CancellationToken ct)
    {
        if (!BibleReference.TryParse(reference, out BibleReference? parsed))
        {
            throw new McpException($"\"{reference}\" is not a Bible reference. Write it as \"John 3:16-21\" or \"Psalm 23\".");
        }

        IReadOnlyList<Bible> bibles = await Db.Bibles.ListAsync(ct).ConfigureAwait(false);
        if (bibles.Count == 0)
        {
            throw new McpException("The library has no Bible translation yet. The user can add one in the settings, page \"" + Loc.Get("Settings.Page.Import") + "\".");
        }

        Bible? bible = string.IsNullOrWhiteSpace(translationId)
            ? bibles.Count == 1 ? bibles[0] : null
            : bibles.FirstOrDefault(b => string.Equals(b.TranslationId, translationId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (bible is null)
        {
            throw new McpException("Choose a translationId: " + string.Join(", ", bibles.Select(b => $"{b.TranslationId} ({b.Name})")) + ".");
        }

        BiblePassage? passage = await Db.Bibles.GetPassageAsync(bible.TranslationId, parsed, ct).ConfigureAwait(false);
        return passage is { Verses.Count: > 0 }
            ? passage
            : throw new McpException($"{bible.Name} has no verses for {parsed}. Check the chapter and verse numbers.");
    }

    private static string Required(string? value, string name) =>
        string.IsNullOrWhiteSpace(value) ? throw new McpException($"Give a {name}.") : value.Trim();
}
