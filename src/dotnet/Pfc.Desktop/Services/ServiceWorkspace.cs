// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Show;
using Pfc.Storage;

namespace Pfc.Desktop.Services;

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
        }
        finally
        {
            _gate.Release();
        }

        Opened?.Invoke(id);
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

    /// <summary>Renames the open service.</summary>
    public Task RenameAsync(string name, CancellationToken ct = default) =>
        EditAsync(s => s with { Name = name.Trim() }, null, ct, listChanged: true);

    /// <summary>Renames a service, the open one or another.</summary>
    public async Task RenameServiceAsync(long id, string name, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        if (_current?.Id == id)
        {
            await RenameAsync(name, ct).ConfigureAwait(false);
            return;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Service? service = await _db.Services.GetAsync(id, ct).ConfigureAwait(false);
            if (service is not null)
            {
                await _db.Services.SaveAsync(service with { Name = name.Trim() }, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }

        ServicesChanged?.Invoke();
    }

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
        Service? service = await _db.Services.GetAsync(id, ct).ConfigureAwait(false);
        if (service is null || !await _db.Services.DeleteAsync(id, ct).ConfigureAwait(false))
        {
            return null;
        }

        long? replacement = null;
        bool wasOpen = _current?.Id == id;
        if (wasOpen)
        {
            _current = null;
            IReadOnlyList<ServiceSummary> rest = await ListAsync(ct).ConfigureAwait(false);
            if (rest.Count == 0)
            {
                replacement = await CreateAsync(newServiceName, ct).ConfigureAwait(false);
            }
            else
            {
                await OpenAsync(rest[0].Id, ct).ConfigureAwait(false);
            }
        }

        ServicesChanged?.Invoke();
        return new DeletedService(service, wasOpen, replacement);
    }

    /// <summary>
    /// Brings a deleted service back (it gets a new id) and opens it again when it was open. The empty service that was made
    /// because the deleted one was the last is removed again when nothing was put in it. Returns the new id.
    /// </summary>
    public async Task<long> RestoreServiceAsync(DeletedService deleted, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(deleted);
        long id = await _db.Services.SaveAsync(deleted.Service with { Id = 0 }, ct).ConfigureAwait(false);
        if (deleted.WasOpen)
        {
            await OpenAsync(id, ct).ConfigureAwait(false);
        }

        if (deleted.ReplacementId is { } made && made != _current?.Id
            && await _db.Services.GetAsync(made, ct).ConfigureAwait(false) is { Items.Count: 0 })
        {
            await _db.Services.DeleteAsync(made, ct).ConfigureAwait(false);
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
    public async Task AddItemsToServiceAsync(long serviceId, IReadOnlyList<ServiceItem> newItems, CancellationToken ct = default)
    {
        if (newItems.Count == 0)
        {
            return;
        }

        if (_current?.Id == serviceId)
        {
            await AddItemsAsync(newItems, null, ct).ConfigureAwait(false);
            return;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Service? service = await _db.Services.GetAsync(serviceId, ct).ConfigureAwait(false);
            if (service is null)
            {
                return;
            }

            await _db.Services.SaveAsync(service with { Items = [.. service.Items, .. newItems] }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        ServicesChanged?.Invoke();
    }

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

    /// <summary>Puts removed items back where they were. Does nothing (and returns false) when another service is open by now.</summary>
    public async Task<bool> RestoreItemsAsync(RemovedItems removed, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(removed);
        bool done = false;
        await EditAsync(
            s =>
            {
                if (s.Id != removed.ServiceId)
                {
                    return s;
                }

                var items = s.Items.ToList();
                foreach (RemovedItem r in removed.Items.OrderBy(r => r.Index))
                {
                    if (items.TrueForAll(i => i.Id != r.Item.Id))
                    {
                        items.Insert(Math.Clamp(r.Index, 0, items.Count), r.Item);
                    }
                }

                done = true;
                return s with { Items = items };
            },
            null,
            ct).ConfigureAwait(false);
        return done;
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

    /// <summary>Compiles the open service again (after a song or theme was edited).</summary>
    public Task RecompileAsync(CancellationToken ct = default) => EditAsync(s => s, null, ct, save: false);

    private async Task EditAsync(Func<Service, Service> edit, string? selectItemId, CancellationToken ct, bool listChanged = false, bool save = true)
    {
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
                await _db.Services.SaveAsync(edited, ct).ConfigureAwait(false);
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
    }
}
