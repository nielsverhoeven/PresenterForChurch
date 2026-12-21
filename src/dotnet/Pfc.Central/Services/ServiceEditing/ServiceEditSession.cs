// SPDX-License-Identifier: GPL-3.0-only
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Pfc.Central.Contracts;

namespace Pfc.Central.Services;

/// <summary>What the page says about saving.</summary>
public enum SaveState
{
    /// <summary>Nothing changed since loading.</summary>
    Idle,
    Saving,
    Saved,
    Failed,
}

/// <summary>
/// One open service: loads it, saves every change by itself with the revision it was based on, and never overwrites what
/// someone else saved. Not thread-safe: call it from one synchronisation context (the page's dispatcher).
/// <c>afterRead</c> is for tests: it runs between reading a change from elsewhere and taking it over.
/// </summary>
public sealed class ServiceEditSession(
    LibraryStore store, Guid id, string actor, TimeSpan? debounce = null, Func<Task>? afterRead = null) : IDisposable
{
    private bool _disposed;
    private readonly SemaphoreSlim _saving = new(1, 1);
    private readonly TimeSpan _debounce = debounce ?? TimeSpan.FromMilliseconds(600);
    private long _version;

    /// <summary>Raised when something to show has changed.</summary>
    public event Action? Updated;

    public Guid Id => id;

    public ServiceEditState State { get; private set; } = new();

    public ServiceReferences References { get; private set; } = new();

    /// <summary>False for an unknown or deleted service.</summary>
    public bool Exists { get; private set; }

    public long Revision { get; private set; }

    public bool Dirty { get; private set; }

    public SaveState Save { get; private set; }

    public string? SaveError { get; private set; }

    /// <summary>Something the user has to know, such as a change by someone else. Stays until <see cref="DismissNotice"/>.</summary>
    public string? Notice { get; private set; }

    public void DismissNotice() => Notice = null;

    public async Task LoadAsync()
    {
        LibraryEntry? item = await store.GetAsync(id);
        await ApplyAsync(item);
    }

    /// <summary>
    /// Changes the service and saves it: at once for a structural change, after a pause for typing (a later change restarts the pause).
    /// </summary>
    public async Task ChangeAsync(Action<ServiceEditState> change, bool immediate = true)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (!Exists)
        {
            return;
        }

        change(State);
        long mine = ++_version;
        Dirty = true;
        Save = SaveState.Saving;
        SaveError = null;
        if (immediate)
        {
            await ReloadReferencesAsync();
        }

        Updated?.Invoke();
        if (!immediate)
        {
            await Task.Delay(_debounce);
            if (mine != _version)
            {
                return;
            }
        }

        await FlushAsync();
    }

    /// <summary>Saves what is not saved yet.</summary>
    public async Task FlushAsync()
    {
        if (_disposed)
        {
            return;
        }

        await _saving.WaitAsync();
        try
        {
            while (Dirty && Exists)
            {
                long version = _version;
                Save = SaveState.Saving;
                UpsertResult result;
                try
                {
                    result = await store.UpsertAsync(ItemKinds.Service, id, State.ToPayload(), null, actor, Revision);
                }
                catch (CentralException ex)
                {
                    Fail(ex.Message);
                    break;
                }
                catch (Exception ex) when (ex is DbException or DbUpdateException or IOException)
                {
                    Fail("The server could not store the change.");
                    break;
                }

                if (result.Status == UpsertStatus.Conflict)
                {
                    await ApplyAsync(result.Item);
                    Notice = Exists
                        ? $"Changed by {result.Item!.UpdatedBy}; you now see the newest version. Your last change was not saved."
                        : $"This service was deleted{(result.Item is { } gone ? " by " + gone.UpdatedBy : string.Empty)}.";
                    break;
                }

                Revision = result.Item!.Revision;
                if (version == _version)
                {
                    Dirty = false;
                    Save = SaveState.Saved;
                }
            }
        }
        finally
        {
            _saving.Release();
        }

        Updated?.Invoke();
    }

    /// <summary>Takes over writes from elsewhere. With an unsaved change nothing is replaced: the next save finds the conflict.</summary>
    public async Task OnLibraryChangedAsync(LibraryChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (_disposed)
        {
            return;
        }

        if (change.Id == id)
        {
            // Waits for a running save, so that its own revision is not taken for someone else's.
            await _saving.WaitAsync();
            try
            {
                if (change.Revision <= Revision || Dirty)
                {
                    return;
                }

                long version = _version;
                LibraryEntry? item = await store.GetAsync(id);
                if (afterRead is not null)
                {
                    await afterRead();
                }

                // Typed while reading: keep it; its save finds the conflict and says so.
                if (Dirty || version != _version)
                {
                    return;
                }

                await ApplyAsync(item);
                if (!Exists)
                {
                    Notice = $"This service was deleted{(item is null ? string.Empty : " by " + item.UpdatedBy)}.";
                }
            }
            finally
            {
                _saving.Release();
            }
        }
        else if (change.Kind == ItemKinds.Service)
        {
            return;
        }
        else
        {
            await ReloadReferencesAsync();
        }

        Updated?.Invoke();
    }

    /// <summary>Deletes the service. False (with a notice) when someone else changed it in the meantime.</summary>
    public async Task<bool> DeleteAsync()
    {
        await FlushAsync();
        await _saving.WaitAsync();
        try
        {
            UpsertResult result = await store.DeleteAsync(id, actor, Revision);
            if (result.Status == UpsertStatus.Conflict)
            {
                await ApplyAsync(result.Item);
                Notice = $"Changed by {result.Item?.UpdatedBy}; you now see the newest version. The service was not deleted.";
                Updated?.Invoke();
                return false;
            }

            Exists = false;
            Dirty = false;
            return true;
        }
        finally
        {
            _saving.Release();
        }
    }

    /// <summary>Call after the last <see cref="FlushAsync"/>; a pause that ends later then saves nothing.</summary>
    public void Dispose()
    {
        _disposed = true;
        _saving.Dispose();
    }

    private void Fail(string message)
    {
        Save = SaveState.Failed;
        SaveError = message;
    }

    private async Task ApplyAsync(LibraryEntry? item)
    {
        ServicePayload? payload = item is { Deleted: false, Kind: ItemKinds.Service } ? item.Payload<ServicePayload>() : null;
        Exists = payload is not null;
        Revision = item?.Revision ?? 0;
        State = payload is null ? new ServiceEditState() : ServiceEditState.From(payload);
        _version++;
        Dirty = false;
        Save = SaveState.Idle;
        SaveError = null;
        await ReloadReferencesAsync();
    }

    private async Task ReloadReferencesAsync() => References = await ServiceReferences.LoadAsync(store, [State.ToPayload()]);
}
