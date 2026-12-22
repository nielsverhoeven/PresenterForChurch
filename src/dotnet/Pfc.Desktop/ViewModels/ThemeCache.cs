// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Desktop.ViewModels;

/// <summary>The themes in memory, so that the UI thread can draw thumbnails without touching storage (G-5).</summary>
public sealed class ThemeCache
{
    private volatile Dictionary<long, Theme> _themes = [];
    private volatile Theme _default = Theme.Default;
    private volatile IReadOnlyDictionary<ThemeKind, long> _kindDefaults = new Dictionary<ThemeKind, long>();

    /// <summary>The default theme.</summary>
    public Theme Default => _default;

    /// <summary>The default themes per kind; kinds without one use <see cref="Default"/>.</summary>
    public IReadOnlyDictionary<ThemeKind, long> KindDefaults => _kindDefaults;

    /// <summary>The theme for something of this kind that has none of its own.</summary>
    public Theme DefaultFor(ThemeKind kind) => _kindDefaults.TryGetValue(kind, out long id) ? Get(id) : _default;

    /// <summary>All themes by id.</summary>
    public IReadOnlyDictionary<long, Theme> All => _themes;

    /// <summary>The theme for an id; null or unknown gives the default theme.</summary>
    public Theme Get(long? id) => id is { } i && _themes.TryGetValue(i, out Theme? t) ? t : _default;

    /// <summary>Reads the themes from the library.</summary>
    public async Task ReloadAsync(LibraryDatabase db, CancellationToken ct = default)
    {
        IReadOnlyList<Theme> list = await db.Themes.ListAsync(ct).ConfigureAwait(false);
        Theme def = await db.Themes.GetDefaultAsync(ct).ConfigureAwait(false);
        IReadOnlyDictionary<ThemeKind, long> kinds = await db.Themes.GetKindDefaultsAsync(ct).ConfigureAwait(false);
        _themes = list.ToDictionary(t => t.Id);
        _default = def;
        _kindDefaults = kinds;
    }
}
