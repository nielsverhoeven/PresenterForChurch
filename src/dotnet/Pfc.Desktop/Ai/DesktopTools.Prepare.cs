// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Domain;
using Pfc.Storage;
using Pfc.Sync;

namespace Pfc.Desktop.Ai;

public sealed partial class DesktopTools
{
    /// <summary>The kinds of items that can be added.</summary>
    public enum NewItemKind
    {
        /// <summary>A song.</summary>
        Song,

        /// <summary>A Bible passage.</summary>
        Bible,

        /// <summary>Text slides.</summary>
        Text,

        /// <summary>A picture.</summary>
        Image,
    }

    /// <summary>A service after a change.</summary>
    public sealed record ServiceChange(string Done, ServiceInfo Service);

    /// <summary>A song after a change.</summary>
    public sealed record SongChange(string Done, SongInfo Song);

    // ------------------------------------------------------------------ services

    /// <summary>New service.</summary>
    [McpServerTool(Name = "desktop_create_service", Title = "Create a service", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Creates an empty service. It is not opened: the service that is open in the application stays open. Fill it with desktop_add_service_item.")]
    public async Task<ServiceChange> CreateService(
        [Description("Name, such as \"Sunday morning\".")] string name,
        [Description("Date as yyyy-MM-dd; today when left out.")] DateOnly? date = null,
        CancellationToken cancellationToken = default)
    {
        long id = await _workspace.CreateUnopenedAsync(Required(name, "name"), date ?? DateOnly.FromDateTime(DateTime.Today), cancellationToken).ConfigureAwait(false);
        return await ChangedAsync("Created. It is not open yet; desktop_open_service opens it.", id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Name and date.</summary>
    [McpServerTool(Name = "desktop_update_service", Title = "Rename a service or change its date", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes the name or the date of a service. What you leave out stays as it is.")]
    public Task<ServiceChange> UpdateService(
        [Description("Id from desktop_list_services.")] long serviceId,
        [Description("The new name.")] string? name = null,
        [Description("The new date as yyyy-MM-dd.")] DateOnly? date = null,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(
            serviceId,
            s => s with { Name = string.IsNullOrWhiteSpace(name) ? s.Name : name.Trim(), Date = date ?? s.Date },
            "Changed.",
            cancellationToken,
            guard: true);

    /// <summary>Open.</summary>
    [McpServerTool(Name = "desktop_open_service", Title = "Open a service", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Opens a service in the application, in place of the one that is open. The screens do not change.")]
    public async Task<ServiceChange> OpenService([Description("Id from desktop_list_services.")] long serviceId, CancellationToken cancellationToken = default)
    {
        await ServiceAsync(serviceId, cancellationToken).ConfigureAwait(false);
        if (_workspace.Current?.Id != serviceId && !await _workspace.OpenAsync(serviceId, GuardOpenService, cancellationToken).ConfigureAwait(false))
        {
            throw new McpException($"There is no service with id {serviceId} any more. Look it up with desktop_list_services.");
        }

        return await ChangedAsync("Open.", serviceId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Add.</summary>
    [McpServerTool(Name = "desktop_add_service_item", Title = "Add an item to a service", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Adds a song, a Bible passage, text slides or a picture to a service, at the end or at a position. Lines, verses and long texts are divided over slides by the application.")]
    public async Task<ServiceChange> AddServiceItem(
        [Description("song needs songId; bible needs reference; text needs slides; image needs imagePath.")] NewItemKind kind,
        [Description("Id of the service; leave out for the service that is open.")] long? serviceId = null,
        [Description("Song: id from desktop_search_songs.")] long? songId = null,
        [Description("Song: name of an arrangement from desktop_get_song; leave out for the song's own order.")] string? arrangement = null,
        [Description("Bible: such as \"John 3:16-21\".")] string? reference = null,
        [Description("Bible: id from desktop_list_bibles.")] string? translationId = null,
        [Description("Text or image: title of the item in the service.")] string? title = null,
        [Description("Text: the text of each slide.")] IReadOnlyList<string>? slides = null,
        [Description("Image: full path of a PNG, JPEG or WebP file on this computer; the application keeps its own copy.")] string? imagePath = null,
        [Description("Position in the service, counted from 1; leave out for the end.")] int? position = null,
        [Description("Id from desktop_list_themes; leave out to follow the default theme.")] long? themeId = null,
        CancellationToken cancellationToken = default)
    {
        ServiceItem item;
        switch (kind)
        {
            case NewItemKind.Song:
                Song song = await SongAsync(songId ?? throw new McpException("Give a songId from desktop_search_songs."), cancellationToken).ConfigureAwait(false);
                item = new SongItem(song.Id, ArrangementOf(song, arrangement));
                break;
            case NewItemKind.Bible:
                BiblePassage passage = await PassageAsync(translationId, Required(reference, "reference"), cancellationToken).ConfigureAwait(false);
                item = new BiblePassageItem(passage.Bible.TranslationId, passage.Reference);
                break;
            case NewItemKind.Text:
                string[] texts = [.. (slides ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim())];
                item = texts.Length > 0
                    ? new TextSlidesItem(string.IsNullOrWhiteSpace(title) ? texts[0].Split('\n')[0].Trim() : title.Trim(), texts)
                    : throw new McpException("Give the text of at least one slide in slides.");
                break;
            default:
                item = new ImageItem(await KeepPictureAsync(imagePath, cancellationToken).ConfigureAwait(false), string.IsNullOrWhiteSpace(title) ? null : title.Trim());
                break;
        }

        item = item with { ThemeId = await ThemeAsync(themeId, cancellationToken).ConfigureAwait(false) };
        return await ChangeAsync(
            serviceId,
            s =>
            {
                var items = s.Items.ToList();
                items.Insert(Math.Clamp((position ?? items.Count + 1) - 1, 0, items.Count), item);
                return s with { Items = items };
            },
            $"Added as item {item.Id}.",
            cancellationToken,
            guard: true).ConfigureAwait(false);
    }

    /// <summary>Change.</summary>
    [McpServerTool(Name = "desktop_update_service_item", Title = "Change an item of a service", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Moves an item, or changes its arrangement, theme, title, slides or passage. What you leave out stays as it is.")]
    public async Task<ServiceChange> UpdateServiceItem(
        [Description("Id of the item from desktop_get_service.")] string itemId,
        [Description("Id of the service; leave out for the service that is open.")] long? serviceId = null,
        [Description("New position in the service, counted from 1.")] int? position = null,
        [Description("Song: name of an arrangement; an empty text for the song's own order.")] string? arrangement = null,
        [Description("Id from desktop_list_themes; 0 to follow the default theme.")] long? themeId = null,
        [Description("Text or image: the new title.")] string? title = null,
        [Description("Text: the new text of all slides.")] IReadOnlyList<string>? slides = null,
        [Description("Bible: the new passage.")] string? reference = null,
        [Description("Bible: another translation.")] string? translationId = null,
        CancellationToken cancellationToken = default)
    {
        Service service = await ServiceAsync(serviceId, cancellationToken).ConfigureAwait(false);
        ServiceItem item = service.Items.FirstOrDefault(i => i.Id == itemId) ?? throw NoItem(itemId);
        ServiceItem changed = item;
        void Only<T>(string what)
        {
            if (item is not T)
            {
                throw new McpException($"This item is no {what}, so this cannot be changed. desktop_get_service tells the kind of each item.");
            }
        }

        if (arrangement is not null)
        {
            Only<SongItem>("song");
            Song song = await SongAsync(((SongItem)item).SongId, cancellationToken).ConfigureAwait(false);
            changed = (SongItem)changed with { Arrangement = ArrangementOf(song, arrangement) };
        }

        if (slides is not null)
        {
            Only<TextSlidesItem>("text item");
            string[] texts = [.. slides.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim())];
            changed = texts.Length > 0 ? (TextSlidesItem)changed with { Slides = texts } : throw new McpException("Give the text of at least one slide in slides.");
        }

        if (!string.IsNullOrWhiteSpace(title))
        {
            changed = changed switch
            {
                TextSlidesItem t => t with { Title = title.Trim() },
                ImageItem i => i with { Title = title.Trim() },
                _ => throw new McpException("A song or a Bible passage takes its title from its content. Change the song itself with desktop_update_song."),
            };
        }

        if (reference is not null || translationId is not null)
        {
            Only<BiblePassageItem>("Bible passage");
            var bible = (BiblePassageItem)changed;
            BiblePassage passage = await PassageAsync(translationId ?? bible.TranslationId, reference ?? bible.Reference.ToString(), cancellationToken).ConfigureAwait(false);
            changed = bible with { TranslationId = passage.Bible.TranslationId, Reference = passage.Reference };
        }

        if (themeId is not null)
        {
            changed = changed with { ThemeId = themeId == 0 ? null : await ThemeAsync(themeId, cancellationToken).ConfigureAwait(false) };
        }

        return await ChangeAsync(
            service.Id,
            s =>
            {
                var items = s.Items.ToList();
                int at = items.FindIndex(i => i.Id == itemId);
                // Changed by the operator since it was read: then this call says so instead of undoing that.
                if (at < 0 || System.Text.Json.JsonSerializer.Serialize(items[at]) != System.Text.Json.JsonSerializer.Serialize(item))
                {
                    throw new McpException("This item was changed or removed at the same moment. Read it again with desktop_get_service.");
                }

                items.RemoveAt(at);
                items.Insert(position is { } p ? Math.Clamp(p - 1, 0, items.Count) : at, changed);
                return s with { Items = items };
            },
            "Changed.",
            cancellationToken,
            guard: true).ConfigureAwait(false);
    }

    /// <summary>Remove.</summary>
    [McpServerTool(Name = "desktop_remove_service_item", Title = "Remove an item from a service", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Takes an item out of a service. The song or the picture itself stays in the library.")]
    public Task<ServiceChange> RemoveServiceItem(
        [Description("Id of the item from desktop_get_service.")] string itemId,
        [Description("Id of the service; leave out for the service that is open.")] long? serviceId = null,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(
            serviceId,
            s => s.Items.Any(i => i.Id == itemId) ? s with { Items = [.. s.Items.Where(i => i.Id != itemId)] } : throw NoItem(itemId),
            "Removed.",
            cancellationToken,
            guard: true);

    // ------------------------------------------------------------------ songs

    /// <summary>New song.</summary>
    [McpServerTool(Name = "desktop_create_song", Title = "Add a song to the library", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Adds a song to the library. Use lyrics that the user gives you, never from memory.")]
    public async Task<SongChange> CreateSong(
        [Description("Title.")] string title,
        [Description("The lyrics: sections separated by an empty line, each with a heading line such as \"Verse 1\", \"Chorus\" or \"Bridge\". Repeat a heading without text to repeat that section; the order is then kept as an arrangement.")] string lyrics,
        [Description("Writers of text and music.")] IReadOnlyList<string>? authors = null,
        [Description("Copyright line.")] string? copyright = null,
        [Description("CCLI song number.")] string? ccliNumber = null,
        [Description("Name of the songbook.")] string? songbook = null,
        [Description("Number in the songbook.")] int? songbookNumber = null,
        [Description("Language code of the lyrics, such as en or nl.")] string? language = null,
        [Description("True to add the song although the library has one with this title.")] bool allowDuplicate = false,
        CancellationToken cancellationToken = default)
    {
        string name = Required(title, "title");
        if (!allowDuplicate)
        {
            SongSummary? same = (await Db.Songs.SearchAsync(name, 100, cancellationToken).ConfigureAwait(false))
                .FirstOrDefault(s => string.Equals(s.Title.Trim(), name, StringComparison.OrdinalIgnoreCase));
            if (same is not null)
            {
                throw new McpException($"The library has a song with this title already (id {same.Id}). Use that one, or call again with allowDuplicate when the user wants a second one.");
            }
        }

        var song = new Song
        {
            Title = name,
            Authors = Clean(authors),
            Copyright = Text(copyright),
            CcliNumber = Text(ccliNumber),
            Songbook = Text(songbook),
            SongbookNumber = songbookNumber,
            Language = Text(language),
        };
        return await SaveAsync(null, WithLyrics(song, lyrics, []), "Added to the library.", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Change a song.</summary>
    [McpServerTool(Name = "desktop_update_song", Title = "Change a song in the library", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes a song in the library, for every service that uses it. What you leave out stays as it is; an empty text clears a field. The lyrics are replaced as a whole: read them with desktop_get_song first. Empty lines within a section are not kept.")]
    public async Task<SongChange> UpdateSong(
        [Description("Id from desktop_search_songs.")] long songId,
        [Description("The new title.")] string? title = null,
        [Description("All lyrics, written as for desktop_create_song.")] string? lyrics = null,
        [Description("Writers of text and music.")] IReadOnlyList<string>? authors = null,
        [Description("Copyright line.")] string? copyright = null,
        [Description("CCLI song number.")] string? ccliNumber = null,
        [Description("Name of the songbook.")] string? songbook = null,
        [Description("Number in the songbook; 0 to clear it.")] int? songbookNumber = null,
        [Description("Language code of the lyrics, such as en or nl.")] string? language = null,
        CancellationToken cancellationToken = default)
    {
        Song loaded = await SongAsync(songId, cancellationToken).ConfigureAwait(false);
        var lost = new List<string>();
        Song edited = loaded with
        {
            Title = title is null ? loaded.Title : Required(title, "title"),
            Authors = authors is null ? loaded.Authors : Clean(authors),
            Copyright = copyright is null ? loaded.Copyright : Text(copyright),
            CcliNumber = ccliNumber is null ? loaded.CcliNumber : Text(ccliNumber),
            Songbook = songbook is null ? loaded.Songbook : Text(songbook),
            SongbookNumber = songbookNumber is null ? loaded.SongbookNumber : songbookNumber == 0 ? null : songbookNumber,
            Language = language is null ? loaded.Language : Text(language),
        };
        if (lyrics is not null)
        {
            edited = WithLyrics(edited, lyrics, lost);
        }

        string done = lost.Count == 0
            ? "Changed."
            : "Changed. These sections no longer exist and were taken out of the arrangements: " + string.Join(", ", lost) + ".";
        if (lyrics is not null)
        {
            done += NotSung(edited);
        }

        // As late as possible: the operator may have started in the meantime.
        if (_workspace.Current?.Items.OfType<SongItem>().Any(i => i.SongId == songId) == true)
        {
            GuardOpenService();
        }

        return await SaveAsync(loaded, edited, done, cancellationToken).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ shared

    private void GuardOpenService()
    {
        if (OnScreen && !_liveControl())
        {
            throw new McpException(
                $"Something is on the screens, so the open service is left alone. The user can clear the screens, or switch on {LiveSetting}. Other services can be prepared now.");
        }
    }

    private static McpException NoItem(string itemId) => new($"This service has no item {itemId}. Look it up with desktop_get_service.");

    private async Task<ServiceChange> ChangeAsync(long? serviceId, Func<Service, Service> edit, string done, CancellationToken ct, bool guard = false)
    {
        long id = (await ServiceAsync(serviceId, ct).ConfigureAwait(false)).Id;
        SavedService saved = await _workspace.ChangeServiceAsync(
            id,
            s =>
            {
                // Inside the gate, so that no other service can be opened in between.
                if (guard && _workspace.Current?.Id == id)
                {
                    GuardOpenService();
                }

                return edit(s);
            },
            ct).ConfigureAwait(false)
            ?? throw new McpException($"There is no service with id {id} any more. Look it up with desktop_list_services.");
        return new ServiceChange(
            saved.SavedAsCopy ? done + " The service was changed elsewhere at the same time, so this is a local copy." : done,
            await InfoAsync(saved.Service, slides: false, ct).ConfigureAwait(false));
    }

    private async Task<ServiceChange> ChangedAsync(string done, long id, CancellationToken ct) =>
        new(done, await InfoAsync(await ServiceAsync(id, ct).ConfigureAwait(false), slides: false, ct).ConfigureAwait(false));

    private async Task<SongChange> SaveAsync(Song? loaded, Song edited, string done, CancellationToken ct)
    {
        LocalSave saved = await LocalEdits.SaveSongAsync(Db, loaded, edited, ct).ConfigureAwait(false);
        await _songSaved().ConfigureAwait(false);
        return new SongChange(
            saved.SavedAsCopy ? done + $" The song was changed elsewhere at the same time, so this is a copy: \"{saved.Name}\"." : done,
            Info(await SongAsync(saved.Id, ct).ConfigureAwait(false)));
    }

    private static string NotSung(Song song)
    {
        string[] missing = [.. song.Sections.Except(song.ResolveSections()).Select(s => s.Label)];
        return missing.Length == 0
            ? string.Empty
            : $" The default arrangement \"{song.DefaultArrangement}\" does not contain {string.Join(", ", missing)}, so that is not shown. To change the order, write the lyrics in the order they are sung, with a heading for every repeat.";
    }

    /// <summary>Puts a lyrics text in a song. Labels that arrangements lose are added to <paramref name="lost"/>.</summary>
    private static Song WithLyrics(Song song, string lyrics, List<string> lost)
    {
        ParsedLyrics parsed = SongLyrics.Parse(lyrics, song.Sections.Select(s => (s.Kind, s.Number, s.CustomName)));
        if (!parsed.Sections.Any(s => s.Text.Trim().Length > 0))
        {
            throw new McpException("The lyrics are empty. Give the text of at least one section.");
        }

        // Sections that shared a name before (two with the same name of their own) may go on doing so.
        string? twice = parsed.Sections.GroupBy(s => s.Label, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(g => g.Count() > Math.Max(1, song.Sections.Count(s => string.Equals(s.Label, g.Key, StringComparison.OrdinalIgnoreCase))))?.Key;
        if (twice is not null)
        {
            throw new McpException($"Section {twice} is there twice with different text. Give each section its own number.");
        }

        var labels = parsed.Sections.Select(s => s.Label).ToHashSet(StringComparer.OrdinalIgnoreCase);
        lost.AddRange(song.Arrangements.SelectMany(a => a.SectionLabels).Where(l => !labels.Contains(l)).Distinct(StringComparer.OrdinalIgnoreCase));
        List<Arrangement> arrangements = [.. song.Arrangements
            .Select(a => a with { SectionLabels = [.. a.SectionLabels.Where(labels.Contains)] })
            .Where(a => a.SectionLabels.Count > 0)];
        string? standard = arrangements.Any(a => string.Equals(a.Name, song.DefaultArrangement, StringComparison.OrdinalIgnoreCase)) ? song.DefaultArrangement : null;
        if (parsed.HasRepeats)
        {
            Arrangement? same = arrangements.FirstOrDefault(a => a.SectionLabels.SequenceEqual(parsed.Order, StringComparer.OrdinalIgnoreCase));
            if (same is null)
            {
                string basis = Loc.Get("Arrangement.DefaultName");
                string name = basis;
                for (int n = 2; arrangements.Any(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)); n++)
                {
                    name = basis + " " + n.ToString(CultureInfo.InvariantCulture);
                }

                arrangements.Add(same = new Arrangement(name, parsed.Order));
            }

            standard = same.Name;
        }

        return song with
        {
            Sections = [.. parsed.Sections.Select(s => new SongSection(s.Kind, s.Number, [.. SongLyrics.Lines(s.Text)], s.CustomName))],
            Arrangements = arrangements,
            DefaultArrangement = standard,
        };
    }

    private static string? ArrangementOf(Song song, string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? null
            : song.Arrangements.FirstOrDefault(a => string.Equals(a.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))?.Name
              ?? throw new McpException(song.Arrangements.Count == 0
                  ? $"\"{song.Title}\" has no arrangements; leave arrangement out."
                  : $"\"{song.Title}\" has no arrangement \"{name}\". It has: {string.Join(", ", song.Arrangements.Select(a => a.Name))}.");

    private async Task<long?> ThemeAsync(long? id, CancellationToken ct) =>
        id is null || await Db.Themes.GetAsync(id.Value, ct).ConfigureAwait(false) is not null
            ? id
            : throw new McpException($"There is no theme with id {id}. Look it up with desktop_list_themes.");

    private static string ImageFile(string? path)
    {
        string full = Required(path, "path of a picture");
        if (!Path.IsPathFullyQualified(full) || !MediaLibrary.IsPicture(full))
        {
            throw new McpException("Give the full path of a PNG, JPEG or WebP file on this computer.");
        }

        return File.Exists(full) ? full : throw new McpException($"There is no file {full}.");
    }

    // A service keeps its own copy, as with a picture that the operator adds.
    private async Task<string> KeepPictureAsync(string? path, CancellationToken ct)
    {
        string full = ImageFile(path);
        try
        {
            return await MediaLibrary.KeepAsync(Db.Path, full, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new McpException($"The picture could not be copied to the library: {ex.Message}");
        }
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IReadOnlyList<string> Clean(IReadOnlyList<string>? values) => [.. (values ?? []).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim())];
}
