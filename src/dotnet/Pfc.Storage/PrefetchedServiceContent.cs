// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;

namespace Pfc.Storage;

/// <summary>
/// <see cref="IServiceContent"/> that has everything a service needs in memory: loaded asynchronously from the library
/// before the service is compiled, so that compiling and showing need no I/O.
/// </summary>
public sealed class PrefetchedServiceContent : IServiceContent
{
    private readonly Dictionary<long, Song> _songs;
    private readonly Dictionary<long, Theme> _themes;
    private readonly Dictionary<(string, BibleReference), BiblePassage> _passages;
    private readonly Theme _default;
    private readonly IReadOnlyDictionary<ThemeKind, long> _kindDefaults;

    private PrefetchedServiceContent(Dictionary<long, Song> songs, Dictionary<long, Theme> themes,
        Dictionary<(string, BibleReference), BiblePassage> passages, Theme def,
        IReadOnlyDictionary<ThemeKind, long> kindDefaults, SlideOptions options)
    {
        _songs = songs;
        _themes = themes;
        _passages = passages;
        _default = def;
        _kindDefaults = kindDefaults;
        Options = options;
    }

    /// <inheritdoc />
    public SlideOptions Options { get; }

    /// <summary>Loads the songs, passages and themes used by <paramref name="service"/>.</summary>
    public static async Task<PrefetchedServiceContent> LoadAsync(LibraryDatabase db, Service service, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(service);
        IReadOnlyList<Song> songs = await db.Songs.GetManyAsync(service.Items.OfType<SongItem>().Select(i => i.SongId), cancellationToken).ConfigureAwait(false);
        Theme def = await db.Themes.GetDefaultAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyDictionary<ThemeKind, long> kindDefaults = await db.Themes.GetKindDefaultsAsync(cancellationToken).ConfigureAwait(false);
        var themes = new Dictionary<long, Theme>();
        foreach (long id in service.Items.Where(i => i.ThemeId is not null).Select(i => i.ThemeId!.Value).Concat(kindDefaults.Values).Distinct())
        {
            if (await db.Themes.GetAsync(id, cancellationToken).ConfigureAwait(false) is { } t)
            {
                themes[id] = t;
            }
        }

        var passages = new Dictionary<(string, BibleReference), BiblePassage>();
        foreach (BiblePassageItem item in service.Items.OfType<BiblePassageItem>())
        {
            if (!passages.ContainsKey((item.TranslationId, item.Reference))
                && await db.Bibles.GetPassageAsync(item.TranslationId, item.Reference, cancellationToken).ConfigureAwait(false) is { } p)
            {
                passages[(item.TranslationId, item.Reference)] = p;
            }
        }

        IReadOnlyDictionary<string, string> settings = await db.Settings.GetAllAsync(cancellationToken).ConfigureAwait(false);
        string? licence = settings.GetValueOrDefault(SettingKeys.CcliLicenceNumber);
        var options = new SlideOptions(string.IsNullOrWhiteSpace(licence) ? null : licence)
        {
            Lines = new SongLines(
                SongLines.Parse(settings.GetValueOrDefault(SettingKeys.SongLinesAudience)),
                SongLines.Parse(settings.GetValueOrDefault(SettingKeys.SongLinesStream)),
                SongLines.Parse(settings.GetValueOrDefault(SettingKeys.SongLinesStage))),
        };
        return new PrefetchedServiceContent(songs.ToDictionary(s => s.Id), themes, passages, def, kindDefaults, options);
    }

    /// <inheritdoc />
    public Song? GetSong(long songId) => _songs.GetValueOrDefault(songId);

    /// <inheritdoc />
    public BiblePassage? GetPassage(string translationId, BibleReference reference) => _passages.GetValueOrDefault((translationId, reference));

    /// <inheritdoc />
    public Theme GetTheme(long? themeId) => themeId is { } id && _themes.TryGetValue(id, out Theme? t) ? t : _default;

    /// <inheritdoc />
    public long? DefaultThemeId(ServiceItemKind kind) => _kindDefaults.TryGetValue(ThemeLayout.KindFor(kind), out long id) ? id : null;
}
