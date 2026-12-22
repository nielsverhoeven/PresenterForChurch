// SPDX-License-Identifier: GPL-3.0-only
using System.IO;

namespace Pfc.Domain;

/// <summary>In-memory content a service is compiled from. Implementations must not do I/O.</summary>
public interface IServiceContent
{
    /// <summary>Slide generation settings.</summary>
    SlideOptions Options { get; }

    /// <summary>A song by id, or null.</summary>
    Song? GetSong(long songId);

    /// <summary>A passage, or null when the translation or verses are not available.</summary>
    BiblePassage? GetPassage(string translationId, BibleReference reference);

    /// <summary>A theme by id; null or unknown ids give the default theme.</summary>
    Theme GetTheme(long? themeId);

    /// <summary>The theme for items of this kind that have none of their own; null = the general default theme.</summary>
    long? DefaultThemeId(ServiceItemKind kind) => null;
}

/// <summary>Simple dictionary based <see cref="IServiceContent"/> (tests, hosts that prefetch).</summary>
public sealed class InMemoryServiceContent : IServiceContent
{
    private readonly Dictionary<long, Song> _songs = [];
    private readonly Dictionary<long, Theme> _themes = [];
    private readonly Dictionary<(string, BibleReference), BiblePassage> _passages = [];

    /// <summary>Theme used for unknown ids.</summary>
    public Theme DefaultTheme { get; set; } = Theme.Default;

    /// <summary>Default themes per kind of item; kinds that are not in it use <see cref="DefaultTheme"/>.</summary>
    public Dictionary<ServiceItemKind, long> DefaultThemeIds { get; } = [];

    /// <inheritdoc />
    public SlideOptions Options { get; set; } = new();

    /// <summary>Adds a song.</summary>
    public InMemoryServiceContent Add(Song song) { _songs[song.Id] = song; return this; }

    /// <summary>Adds a theme.</summary>
    public InMemoryServiceContent Add(Theme theme) { _themes[theme.Id] = theme; return this; }

    /// <summary>Adds a passage for the given item reference.</summary>
    public InMemoryServiceContent Add(string translationId, BibleReference reference, BiblePassage passage)
    {
        _passages[(translationId, reference)] = passage;
        return this;
    }

    /// <inheritdoc />
    public Song? GetSong(long songId) => _songs.GetValueOrDefault(songId);

    /// <inheritdoc />
    public BiblePassage? GetPassage(string translationId, BibleReference reference) => _passages.GetValueOrDefault((translationId, reference));

    /// <inheritdoc />
    public Theme GetTheme(long? themeId) => themeId is { } id && _themes.TryGetValue(id, out Theme? t) ? t : DefaultTheme;

    /// <inheritdoc />
    public long? DefaultThemeId(ServiceItemKind kind) => DefaultThemeIds.TryGetValue(kind, out long id) ? id : null;
}

/// <summary>A service item with its slides generated, ready to be shown.</summary>
/// <param name="ItemId">The service item id.</param>
/// <param name="Kind">The kind of item.</param>
/// <param name="Title">Title for the outline.</param>
/// <param name="ThemeId">The theme of the item, else the default theme for its kind; null for the general default theme.</param>
/// <param name="Slides">Pre-generated slides.</param>
/// <param name="SongId">Song id for song items (CCLI usage logging).</param>
/// <param name="CcliNumber">CCLI song number for song items.</param>
/// <param name="Problem">Set when the content could not be resolved (missing song or passage); the item then has no slides.</param>
public sealed record CompiledServiceItem(
    string ItemId,
    ServiceItemKind Kind,
    string Title,
    long? ThemeId,
    IReadOnlyList<Slide> Slides,
    long? SongId = null,
    string? CcliNumber = null,
    string? Problem = null);

/// <summary>A service with all slides pre-generated: the snapshot <c>Pfc.Show</c> works on.</summary>
public sealed record CompiledService(long ServiceId, string Name, IReadOnlyList<CompiledServiceItem> Items);

/// <summary>Turns a <see cref="Service"/> into a <see cref="CompiledService"/>.</summary>
public static class ServiceCompiler
{
    /// <summary>Compiles all items. Missing content gives an item without slides and a problem text.</summary>
    public static CompiledService Compile(Service service, IServiceContent content)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(content);
        return new CompiledService(service.Id, service.Name, service.Items.Select(i => CompileItem(i, content)).ToArray());
    }

    /// <summary>Compiles one item.</summary>
    public static CompiledServiceItem CompileItem(ServiceItem item, IServiceContent content)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(content);
        long? themeId = item.ThemeId ?? content.DefaultThemeId(item.Kind);
        Theme theme = content.GetTheme(themeId);
        switch (item)
        {
            case SongItem s:
            {
                Song? song = content.GetSong(s.SongId);
                if (song is null)
                {
                    return new CompiledServiceItem(item.Id, item.Kind, $"Song #{s.SongId} (missing)", themeId, [], s.SongId, null, ServiceProblems.SongNotFound);
                }

                return new CompiledServiceItem(item.Id, item.Kind, song.Title, themeId,
                    SlideGenerator.ForSong(song, s.Arrangement, theme, content.Options), song.Id, song.CcliNumber);
            }

            case BiblePassageItem b:
            {
                BiblePassage? passage = content.GetPassage(b.TranslationId, b.Reference);
                string lang = passage?.Bible.Language ?? "en";
                string title = $"{b.Reference.Format(lang)} ({passage?.Bible.Name ?? b.TranslationId})";
                if (passage is null || passage.Verses.Count == 0)
                {
                    return new CompiledServiceItem(item.Id, item.Kind, title, themeId, [], null, null, ServiceProblems.PassageNotAvailable);
                }

                return new CompiledServiceItem(item.Id, item.Kind, title, themeId, SlideGenerator.ForPassage(passage, theme));
            }

            case TextSlidesItem t:
                return new CompiledServiceItem(item.Id, item.Kind, t.Title, themeId, SlideGenerator.ForTextSlides(t));
            case ImageItem img:
                return new CompiledServiceItem(item.Id, item.Kind, img.Title ?? Path.GetFileName(img.Path), themeId, SlideGenerator.ForImage(img));
            default:
                throw new NotSupportedException(item.GetType().Name);
        }
    }
}

/// <summary>Why an item of a compiled service has no slides (<see cref="CompiledServiceItem.Problem"/>). The UI translates these.</summary>
public static class ServiceProblems
{
    /// <summary>The song is no longer in the library.</summary>
    public const string SongNotFound = "Song not found";

    /// <summary>The translation is not in the library, or it does not contain the passage.</summary>
    public const string PassageNotAvailable = "Passage not available";
}
