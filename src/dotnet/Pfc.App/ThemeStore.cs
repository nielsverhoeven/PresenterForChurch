// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.App;

/// <summary>
/// The themes in memory. The scene path (<c>ShowController.StateChanged</c> → engine) resolves themes through
/// <see cref="Get"/>, which never touches SQLite (G-5); <see cref="ReloadAsync"/> refreshes the copy on change.
/// </summary>
public sealed class ThemeStore
{
    private readonly LibraryDatabase _db;
    private volatile Dictionary<long, Theme> _themes = [];
    private volatile Theme _default = Theme.Default;

    /// <summary>Creates an empty store; call <see cref="ReloadAsync"/>.</summary>
    public ThemeStore(LibraryDatabase db) => _db = db ?? throw new ArgumentNullException(nameof(db));

    /// <summary>Raised (from the reloading thread) after the themes were replaced.</summary>
    public event Action? Changed;

    /// <summary>The default theme.</summary>
    public Theme Default => _default;

    /// <summary>The theme for an id; null or unknown gives the default theme. Memory only.</summary>
    public Theme Get(long? id) => id is { } i && _themes.TryGetValue(i, out Theme? t) ? t : _default;

    /// <summary>Reads all themes from the library.</summary>
    public async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<Theme> list = await _db.Themes.ListAsync(cancellationToken).ConfigureAwait(false);
        Theme def = await _db.Themes.GetDefaultAsync(cancellationToken).ConfigureAwait(false);
        _themes = list.ToDictionary(t => t.Id);
        _default = def;
        Changed?.Invoke();
    }
}
