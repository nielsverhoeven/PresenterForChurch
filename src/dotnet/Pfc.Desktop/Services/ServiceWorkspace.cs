// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Show;
using Pfc.Storage;
using Pfc.Sync;

namespace Pfc.Desktop.Services;

/// <summary>
/// The service being edited: persists every edit through <see cref="LibraryDatabase"/> (off the UI thread, serialised), compiles it
/// and hands the result to <see cref="ShowController"/> as <see cref="ServiceUpdate"/>, which never changes what is live (B08 AC3).
/// Opening a service issues <see cref="ServiceLoad"/>.
/// </summary>
public sealed class ServiceWorkspace : IDisposable
{
    private readonly LibraryDatabase _db;
    private readonly ShowController _show;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Service? _current;

    /// <summary>Creates the workspace.</summary>
    public ServiceWorkspace(LibraryDatabase db, ShowController show)
    {
        _db = db;
        _show = show;
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    /// <summary>The service as stored, or null when none is open.</summary>
    public Service? Current => _current;

    /// <summary>Raised (from a background thread) when the list of services or the name of the open service changed.</summary>
    public event Action? ServicesChanged;

    /// <summary>
    /// Raised (from a background thread) with the new name when an edit could not overwrite the stored service, because something
    /// else (a sync) changed or removed it, and was saved as a local copy that is now the open service.
    /// </summary>
    public event Action<string>? SavedAsCopy;

    /// <summary>
    /// The stored form of the open service changed outside this workspace (a sync): the editing copy is read again. What is live
    /// stays on screen (G-6). A service that was removed stays open; the next edit saves it as a copy.
    /// </summary>
    public async Task ReloadAsync(long id, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_current is not { } current || current.Id != id
                || await _db.Services.GetAsync(id, ct).ConfigureAwait(false) is not { } stored || LocalEdits.SameService(stored, current))
            {
                return;
            }

            _current = stored;
            CompiledService compiled = await _db.CompileServiceAsync(stored, ct).ConfigureAwait(false);
            _show.Execute(new ServiceUpdate(compiled), CommandOrigin.Operator);
        }
        finally
        {
            _gate.Release();
        }

        ServicesChanged?.Invoke();
    }

    /// <summary>All services, newest first.</summary>
    public Task<IReadOnlyList<ServiceSummary>> ListAsync(CancellationToken ct = default) => _db.Services.ListAsync(ct);

    /// <summary>Opens a service: compiles it and loads it into the controller. What is live stays on screen.</summary>
    public async Task<bool> OpenAsync(long id, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Service? service = await _db.Services.GetAsync(id, ct).ConfigureAwait(false);
            if (service is null)
            {
                return false;
            }

            _current = service;
            CompiledService compiled = await _db.CompileServiceAsync(service, ct).ConfigureAwait(false);
            _show.Execute(new ServiceLoad(compiled), CommandOrigin.Operator);
            await _db.Settings.SetAsync(Hosting.SettingNames.LastServiceId, id.ToString(System.Globalization.CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Opens the service that was open last, or the newest one; creates one when the library has none.</summary>
    public async Task OpenInitialAsync(string defaultName, CancellationToken ct = default)
    {
        IReadOnlyList<ServiceSummary> all = await ListAsync(ct).ConfigureAwait(false);
        if (all.Count == 0)
        {
            await CreateAsync(defaultName, ct).ConfigureAwait(false);
            return;
        }

        string? last = await _db.Settings.GetAsync(Hosting.SettingNames.LastServiceId, ct).ConfigureAwait(false);
        long id = long.TryParse(last, out long l) && all.Any(s => s.Id == l) ? l : all[0].Id;
        await OpenAsync(id, ct).ConfigureAwait(false);
    }

    /// <summary>Creates an empty service and opens it.</summary>
    public async Task<long> CreateAsync(string name, CancellationToken ct = default)
    {
        long id = await _db.Services.SaveAsync(new Service { Name = name.Trim() }, ct).ConfigureAwait(false);
        await OpenAsync(id, ct).ConfigureAwait(false);
        ServicesChanged?.Invoke();
        return id;
    }

    /// <summary>Renames the open service.</summary>
    public Task RenameAsync(string name, CancellationToken ct = default) =>
        EditAsync(s => s with { Name = name.Trim() }, null, ct, listChanged: true);

    /// <summary>Deletes the open service and opens another one (a new one when it was the last).</summary>
    public async Task DeleteCurrentAsync(string newServiceName, CancellationToken ct = default)
    {
        Service? current = _current;
        if (current is null)
        {
            return;
        }

        await _db.Services.DeleteAsync(current.Id, ct).ConfigureAwait(false);
        _current = null;
        IReadOnlyList<ServiceSummary> rest = await ListAsync(ct).ConfigureAwait(false);
        if (rest.Count == 0)
        {
            await CreateAsync(newServiceName, ct).ConfigureAwait(false);
        }
        else
        {
            await OpenAsync(rest[0].Id, ct).ConfigureAwait(false);
        }

        ServicesChanged?.Invoke();
    }

    /// <summary>Adds an item (at the end, or at <paramref name="index"/>) and selects it in the grid.</summary>
    public Task AddItemAsync(ServiceItem item, int? index = null, CancellationToken ct = default) =>
        EditAsync(
            s =>
            {
                var items = s.Items.ToList();
                items.Insert(Math.Clamp(index ?? items.Count, 0, items.Count), item);
                return s with { Items = items };
            },
            item.Id,
            ct);

    /// <summary>Removes an item.</summary>
    public Task RemoveItemAsync(string itemId, CancellationToken ct = default) =>
        EditAsync(s => s with { Items = s.Items.Where(i => i.Id != itemId).ToList() }, null, ct);

    /// <summary>Moves an item by <paramref name="delta"/> positions.</summary>
    public Task MoveItemAsync(string itemId, int delta, CancellationToken ct = default) =>
        EditAsync(
            s =>
            {
                var items = s.Items.ToList();
                int from = items.FindIndex(i => i.Id == itemId);
                if (from < 0)
                {
                    return s;
                }

                int to = Math.Clamp(from + delta, 0, items.Count - 1);
                ServiceItem it = items[from];
                items.RemoveAt(from);
                items.Insert(to, it);
                return s with { Items = items };
            },
            itemId,
            ct);

    /// <summary>Moves an item to an absolute position.</summary>
    public Task MoveItemToAsync(string itemId, int newIndex, CancellationToken ct = default)
    {
        int from = _current?.Items.ToList().FindIndex(i => i.Id == itemId) ?? -1;
        return from < 0 ? Task.CompletedTask : MoveItemAsync(itemId, newIndex - from, ct);
    }

    /// <summary>Chooses the arrangement of a song item (null = the song's default).</summary>
    public Task SetArrangementAsync(string itemId, string? arrangementName, CancellationToken ct = default) =>
        EditAsync(
            s => s with { Items = s.Items.Select(i => i is SongItem si && si.Id == itemId ? si with { Arrangement = arrangementName } : i).ToList() },
            null,
            ct);

    /// <summary>Gives an item a theme (null = follow the default theme). What is live keeps its look until the next slide.</summary>
    public Task SetThemeAsync(string itemId, long? themeId, CancellationToken ct = default) =>
        EditAsync(s => s with { Items = s.Items.Select(i => i.Id == itemId ? i with { ThemeId = themeId } : i).ToList() }, null, ct);

    /// <summary>Compiles the open service again (after a song or theme was edited).</summary>
    public Task RecompileAsync(CancellationToken ct = default) => EditAsync(s => s, null, ct, save: false);

    private async Task EditAsync(Func<Service, Service> edit, string? selectItemId, CancellationToken ct, bool listChanged = false, bool save = true)
    {
        string? copyName = null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Service? current = _current;
            if (current is null)
            {
                return;
            }

            Service edited = edit(current);
            if (save && !ReferenceEquals(edited, current))
            {
                (edited, bool copied) = await LocalEdits.SaveServiceAsync(_db, current, edited, ct).ConfigureAwait(false);
                if (copied)
                {
                    copyName = edited.Name;
                    listChanged = true;
                    await _db.Settings.SetAsync(Hosting.SettingNames.LastServiceId, edited.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
                }
            }

            _current = edited;
            CompiledService compiled = await _db.CompileServiceAsync(edited, ct).ConfigureAwait(false);
            _show.Execute(new ServiceUpdate(compiled), CommandOrigin.Operator);
            if (selectItemId is not null)
            {
                _show.Execute(new ItemSelect(selectItemId), CommandOrigin.Operator);
            }
        }
        finally
        {
            _gate.Release();
        }

        if (listChanged)
        {
            ServicesChanged?.Invoke();
        }

        if (copyName is not null)
        {
            SavedAsCopy?.Invoke(copyName);
        }
    }
}
