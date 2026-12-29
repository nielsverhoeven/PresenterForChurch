// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Show;
using Pfc.Storage;
using Pfc.Sync;

namespace Pfc.Desktop.Services;

/// <summary>A service as it was written, and whether that became a local copy.</summary>
public sealed record SavedService(Service Service, bool SavedAsCopy);

/// <summary>An item that was removed from a service, with the position it had.</summary>
public sealed record RemovedItem(ServiceItem Item, int Index);

/// <summary>The items removed from a service in one action.</summary>
public sealed record RemovedItems(long ServiceId, IReadOnlyList<RemovedItem> Items);

/// <summary>A deleted service: its content, whether it was open, and the id of the empty service that was made when it was the last one.</summary>
public sealed record DeletedService(Service Service, bool WasOpen, long? ReplacementId);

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

    /// <summary>Raised (from a background thread) after a service was opened, with its id.</summary>
    public event Action<long>? Opened;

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
            CompiledService compiled = await _db.CompileServiceAsync(stored, CancellationToken.None).ConfigureAwait(false);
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
    public Task<bool> OpenAsync(long id, CancellationToken ct = default) => OpenAsync(id, null, ct);

    /// <summary>As <see cref="OpenAsync(long, CancellationToken)"/>, with a check at the moment that nothing else can come in between; it throws to refuse.</summary>
    public async Task<bool> OpenAsync(long id, Action? check, CancellationToken ct = default)
    {
        bool opened;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            check?.Invoke();
            opened = await OpenCoreAsync(id, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        if (opened)
        {
            Opened?.Invoke(id);
        }

        return opened;
    }

    /// <summary>Opens a service; the caller holds the gate.</summary>
    private async Task<bool> OpenCoreAsync(long id, CancellationToken ct)
    {
        Service? service = await _db.Services.GetAsync(id, ct).ConfigureAwait(false);
        if (service is null)
        {
            return false;
        }

        // From here to the end, or not at all: the open service and the show must stay the same one.
        ct = CancellationToken.None;
        _current = service;
        CompiledService compiled = await _db.CompileServiceAsync(service, ct).ConfigureAwait(false);
        _show.Execute(new ServiceLoad(compiled), CommandOrigin.Operator);
        await _db.Settings.SetAsync(Hosting.SettingNames.LastServiceId, id.ToString(System.Globalization.CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
        return true;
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

    /// <summary>Creates an empty service in the library without opening it; what is open stays open.</summary>
    public async Task<long> CreateUnopenedAsync(string name, DateOnly date, CancellationToken ct = default)
    {
        long id = await _db.Services.SaveAsync(new Service { Name = name.Trim(), Date = date }, ct).ConfigureAwait(false);
        ServicesChanged?.Invoke();
        return id;
    }

    /// <summary>
    /// Changes a service, the open one or another (that one in the library only). Nothing is selected in the grid. Returns what was
    /// written (a copy has another id), or null when the service does not exist.
    /// </summary>
    public Task<SavedService?> ChangeServiceAsync(long id, Func<Service, Service> edit, CancellationToken ct = default) =>
        EditServiceAsync(id, edit, null, listChanged: true, ct);

    /// <summary>Renames the open service.</summary>
    public Task RenameAsync(string name, CancellationToken ct = default) =>
        EditAsync(s => s with { Name = name.Trim() }, null, ct, listChanged: true);

    /// <summary>Renames a service, the open one or another.</summary>
    public Task RenameServiceAsync(long id, string name, CancellationToken ct = default) =>
        string.IsNullOrWhiteSpace(name)
            ? Task.CompletedTask
            : EditServiceAsync(id, s => s with { Name = name.Trim() }, null, listChanged: true, ct);

    /// <summary>Deletes the open service and opens another one (a new one when it was the last).</summary>
    public async Task DeleteCurrentAsync(string newServiceName, CancellationToken ct = default)
    {
        if (_current is { } current)
        {
            await DeleteServiceAsync(current.Id, newServiceName, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Deletes a service. When it was the open one, another one is opened (a new one when it was the last). What is live stays on
    /// screen. Returns what <see cref="RestoreServiceAsync"/> needs to bring it back, or null when the service did not exist.
    /// </summary>
    public async Task<DeletedService?> DeleteServiceAsync(long id, string newServiceName, CancellationToken ct = default)
    {
        Service? service;
        bool wasOpen;
        long? replacement = null;
        long? opened = null;

        // Inside the gate: an edit that is still on its way is in the copy that Undo gets, and no service can be opened in
        // between.
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            wasOpen = _current?.Id == id;
            service = wasOpen ? _current : await _db.Services.GetAsync(id, ct).ConfigureAwait(false);
            if (service is null || !await _db.Services.DeleteAsync(id, ct).ConfigureAwait(false))
            {
                return null;
            }

            if (wasOpen)
            {
                _current = null;
                try
                {
                    IReadOnlyList<ServiceSummary> rest = await ListAsync(ct).ConfigureAwait(false);
                    long next = rest.Count > 0
                        ? rest[0].Id
                        : (replacement = await _db.Services.SaveAsync(new Service { Name = newServiceName.Trim() }, ct).ConfigureAwait(false)).Value;
                    if (await OpenCoreAsync(next, ct).ConfigureAwait(false))
                    {
                        opened = next;
                    }
                }
                catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
                {
                    // The service is gone either way; the caller must still get what Undo needs.
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        if (opened is { } openedId)
        {
            Opened?.Invoke(openedId);
        }

        ServicesChanged?.Invoke();
        return new DeletedService(service, wasOpen, replacement);
    }

    /// <summary>
    /// Brings a deleted service back under the id it had (so a song that was already logged for it is not logged again, and
    /// the link with the central library still fits) and opens it again when it was open. The empty service that was made
    /// because the deleted one was the last is removed again when nothing was put in it. Returns the id.
    /// </summary>
    public async Task<long> RestoreServiceAsync(DeletedService deleted, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(deleted);
        long id;
        bool opened = false;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            id = await _db.Services.RestoreAsync(deleted.Service, ct).ConfigureAwait(false);
            if (deleted.WasOpen)
            {
                opened = await OpenCoreAsync(id, ct).ConfigureAwait(false);
            }

            if (deleted.ReplacementId is { } made && made != _current?.Id
                && await _db.Services.GetAsync(made, ct).ConfigureAwait(false) is { Items.Count: 0 })
            {
                await _db.Services.DeleteAsync(made, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }

        if (opened)
        {
            Opened?.Invoke(id);
        }

        ServicesChanged?.Invoke();
        return id;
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

    /// <summary>Adds several items in order (at the end, or from <paramref name="index"/>) and selects the last one in the grid.</summary>
    public Task AddItemsAsync(IReadOnlyList<ServiceItem> newItems, int? index = null, CancellationToken ct = default) =>
        newItems.Count == 0
            ? Task.CompletedTask
            : EditAsync(
                s =>
                {
                    var items = s.Items.ToList();
                    items.InsertRange(Math.Clamp(index ?? items.Count, 0, items.Count), newItems);
                    return s with { Items = items };
                },
                newItems[^1].Id,
                ct);

    /// <summary>
    /// Adds items at the end of a service, the open one or another. Another service is changed in the library only: it is not
    /// opened, and nothing changes in the grid or on the outputs.
    /// </summary>
    public Task AddItemsToServiceAsync(long serviceId, IReadOnlyList<ServiceItem> newItems, CancellationToken ct = default) =>
        newItems.Count == 0
            ? Task.CompletedTask
            : EditServiceAsync(serviceId, s => s with { Items = [.. s.Items, .. newItems] }, newItems[^1].Id, listChanged: true, ct);

    /// <summary>
    /// Adds items to a service, the open one or another, before the item with <paramref name="beforeItemId"/> (null, or an item that
    /// is gone: at the end). For items that arrive some time after the operator asked for them: the service and the place hold
    /// whatever was opened or moved meanwhile, and the selection only follows while nothing is live, because the section keys work
    /// on the selected item. False when the service no longer exists.
    /// </summary>
    public async Task<bool> InsertItemsAsync(long serviceId, IReadOnlyList<ServiceItem> newItems, string? beforeItemId, CancellationToken ct = default) =>
        await EditServiceAsync(
            serviceId,
            s =>
            {
                var items = s.Items.ToList();
                int at = beforeItemId is null ? -1 : items.FindIndex(i => i.Id == beforeItemId);
                items.InsertRange(at < 0 ? items.Count : at, newItems);
                return s with { Items = items };
            },
            newItems.Count > 0 && _show.State.Live is null ? newItems[^1].Id : null,
            listChanged: true,
            ct).ConfigureAwait(false) is not null;

    /// <summary>Removes an item.</summary>
    public Task RemoveItemAsync(string itemId, CancellationToken ct = default) =>
        EditAsync(s => s with { Items = s.Items.Where(i => i.Id != itemId).ToList() }, null, ct);

    /// <summary>
    /// Removes several items and returns them with the positions they had, so that <see cref="RestoreItemsAsync"/> can put them
    /// back. What is live stays on screen, also when its item is removed.
    /// </summary>
    public async Task<RemovedItems?> RemoveItemsAsync(IReadOnlyCollection<string> itemIds, CancellationToken ct = default)
    {
        RemovedItems? removed = null;
        await EditAsync(
            s =>
            {
                var gone = s.Items.Select((item, index) => new RemovedItem(item, index)).Where(r => itemIds.Contains(r.Item.Id)).ToList();
                if (gone.Count == 0)
                {
                    return s;
                }

                removed = new RemovedItems(s.Id, gone);
                return s with { Items = s.Items.Where(i => !itemIds.Contains(i.Id)).ToList() };
            },
            null,
            ct).ConfigureAwait(false);
        return removed;
    }

    /// <summary>
    /// Puts removed items back where they were, in the service they came from: also when another service is open by now (that
    /// service is then changed in the library only). Returns false when the service no longer exists.
    /// </summary>
    public async Task<bool> RestoreItemsAsync(RemovedItems removed, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(removed);
        return await EditServiceAsync(
            removed.ServiceId,
            s =>
            {
                var items = s.Items.ToList();
                foreach (RemovedItem r in removed.Items.OrderBy(r => r.Index))
                {
                    if (items.TrueForAll(i => i.Id != r.Item.Id))
                    {
                        items.Insert(Math.Clamp(r.Index, 0, items.Count), r.Item);
                    }
                }

                return s with { Items = items };
            },
            null,
            listChanged: true,
            ct).ConfigureAwait(false) is not null;
    }

    /// <summary>
    /// Moves several items, keeping their order, so that they start at position <paramref name="insertIndex"/> of the list as it
    /// is now (0 = before the first item, the number of items = after the last).
    /// </summary>
    public Task MoveItemsToAsync(IReadOnlyCollection<string> itemIds, int insertIndex, CancellationToken ct = default) =>
        EditAsync(
            s =>
            {
                var items = s.Items.ToList();
                var moving = items.Where(i => itemIds.Contains(i.Id)).ToList();
                if (moving.Count == 0)
                {
                    return s;
                }

                int at = Math.Clamp(insertIndex, 0, items.Count);
                int before = items.Take(at).Count(i => itemIds.Contains(i.Id));
                items.RemoveAll(i => itemIds.Contains(i.Id));
                items.InsertRange(at - before, moving);
                return items.SequenceEqual(s.Items) ? s : s with { Items = items };
            },
            null,
            ct);

    /// <summary>Gives a text or picture item another title. Other kinds take their title from their content and are left alone.</summary>
    public Task RenameItemAsync(string itemId, string title, CancellationToken ct = default) =>
        string.IsNullOrWhiteSpace(title)
            ? Task.CompletedTask
            : EditAsync(
                s => s with
                {
                    Items = s.Items.Select(i => i.Id != itemId
                        ? i
                        : i switch
                        {
                            TextSlidesItem t => t with { Title = title.Trim() },
                            ImageItem p => p with { Title = title.Trim() },
                            _ => i,
                        }).ToList(),
                },
                null,
                ct);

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
    public Task SetArrangementAsync(string itemId, string? arrangementName, CancellationToken ct = default)
    {
        // "No arrangement" arrives as null or as an empty name; both mean the song's own order.
        var name = string.IsNullOrEmpty(arrangementName) ? null : arrangementName;

        // Choosing the arrangement the item already has changes nothing, so nothing is compiled or sent again. (A view that
        // writes its selection back when it is filled would otherwise start the next round itself.)
        if (_current?.Items.OfType<SongItem>().FirstOrDefault(i => i.Id == itemId) is not { } song
            || (string.IsNullOrEmpty(song.Arrangement) ? null : song.Arrangement) == name)
        {
            return Task.CompletedTask;
        }

        return EditAsync(
            s => s with { Items = s.Items.Select(i => i is SongItem si && si.Id == itemId ? si with { Arrangement = name } : i).ToList() },
            null,
            ct);
    }

    /// <summary>Gives an item a theme (null = follow the default theme). What is live keeps its look until the next slide.</summary>
    public Task SetThemeAsync(string itemId, long? themeId, CancellationToken ct = default) =>
        EditAsync(s => s with { Items = s.Items.Select(i => i.Id == itemId ? i with { ThemeId = themeId } : i).ToList() }, null, ct);

    /// <summary>Compiles the open service again (after a song or theme was edited).</summary>
    public Task RecompileAsync(CancellationToken ct = default) => EditAsync(s => s, null, ct, save: false);

    private async Task EditAsync(Func<Service, Service> edit, string? selectItemId, CancellationToken ct, bool listChanged = false, bool save = true)
    {
        string? copyName;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_current is null)
            {
                return;
            }

            copyName = await EditOpenCoreAsync(edit, selectItemId, save, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        if (listChanged || copyName is not null)
        {
            ServicesChanged?.Invoke();
        }

        if (copyName is not null)
        {
            SavedAsCopy?.Invoke(copyName);
        }
    }

    /// <summary>
    /// Changes one service by id. Which path it takes is decided inside the gate: the open service is changed as every edit is,
    /// another one in the library only (it is not opened; nothing changes in the grid or on the outputs). Null when it does not
    /// exist.
    /// </summary>
    private async Task<SavedService?> EditServiceAsync(long id, Func<Service, Service> edit, string? selectItemId, bool listChanged, CancellationToken ct)
    {
        string? copyName = null;
        SavedService saved;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_current?.Id == id)
            {
                copyName = await EditOpenCoreAsync(edit, selectItemId, save: true, ct).ConfigureAwait(false);
                saved = new SavedService(_current!, copyName is not null);
            }
            else
            {
                Service? service = await _db.Services.GetAsync(id, ct).ConfigureAwait(false);
                if (service is null)
                {
                    return null;
                }

                (Service written, bool copied) = await LocalEdits.SaveServiceAsync(_db, service, edit(service), ct).ConfigureAwait(false);
                saved = new SavedService(written, copied);
            }
        }
        finally
        {
            _gate.Release();
        }

        if (listChanged || copyName is not null)
        {
            ServicesChanged?.Invoke();
        }

        if (copyName is not null)
        {
            SavedAsCopy?.Invoke(copyName);
        }

        return saved;
    }

    /// <summary>
    /// Changes the open service; the caller holds the gate and has checked that one is open. Returns the name of the local copy
    /// when the edit could not overwrite the stored service and was saved as one (see <see cref="SavedAsCopy"/>), otherwise null.
    /// </summary>
    private async Task<string?> EditOpenCoreAsync(Func<Service, Service> edit, string? selectItemId, bool save, CancellationToken ct)
    {
        // From here to the end, or not at all: what is saved must also be in the show.
        ct.ThrowIfCancellationRequested();
        ct = CancellationToken.None;
        string? copyName = null;
        Service current = _current!;
        Service edited = edit(current);
        if (save && !ReferenceEquals(edited, current))
        {
            (edited, bool copied) = await LocalEdits.SaveServiceAsync(_db, current, edited, ct).ConfigureAwait(false);
            if (copied)
            {
                copyName = edited.Name;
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

        return copyName;
    }
}
