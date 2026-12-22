// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;
using Pfc.Show;
using Pfc.Storage;

namespace Pfc.Desktop.ViewModels;

/// <summary>One row of the service list.</summary>
public sealed partial class ServiceRowViewModel : ObservableObject
{
    [ObservableProperty]
    private int _number;

    [ObservableProperty]
    private bool _isLive;

    [ObservableProperty]
    private string _title = string.Empty;

    /// <summary>False while the filter of the panel hides this row.</summary>
    [ObservableProperty]
    private bool _matchesFilter = true;

    /// <summary>True while the title is being typed in the row.</summary>
    [ObservableProperty]
    private bool _isRenaming;

    /// <summary>The title as it is being typed.</summary>
    [ObservableProperty]
    private string _editTitle = string.Empty;

    /// <summary>True for a text or picture item: its title is its own, so it can be renamed here.</summary>
    public bool CanRename => Kind is ServiceItemKind.TextSlides or ServiceItemKind.Image;

    /// <summary>Id of the service item.</summary>
    public required string ItemId { get; init; }

    /// <summary>Kind of the item (icon).</summary>
    public required ServiceItemKind Kind { get; init; }

    /// <summary>Number of slides.</summary>
    public int SlideCount { get; init; }

    /// <summary>Problem text when content is missing, else null.</summary>
    public string? Problem { get; init; }

    /// <summary>True when the item has a problem.</summary>
    public bool HasProblem => Problem is not null;

    /// <summary>Tooltip text.</summary>
    public string Tooltip => Options.ProblemText(Problem) ?? Loc.Format("Service.SlideCount", SlideCount);
}

/// <summary>
/// The services of the library and the items of the open one: opening, creating, renaming and deleting services; selecting,
/// moving, renaming and removing items. Removing asks no question: it can be undone for <see cref="UndoDuration"/>.
/// </summary>
public sealed partial class ServicePanelViewModel : ObservableObject
{
    private readonly ServiceWorkspace _workspace;
    private readonly ShowController _show;
    private readonly Action<Exception> _onError;
    private readonly IUiDispatcher _ui;
    private ServiceOutline? _outline;
    private bool _applying;
    private IReadOnlyList<ServiceRowViewModel> _selectedRows = [];
    private readonly Lock _undoLock = new();
    private readonly List<(string Message, Func<Task> Undo)> _undos = [];
    private long _undoVersion;
    private long? _renameWhenListed;
    private long _refreshRequest;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedIsSong))]
    [NotifyPropertyChangedFor(nameof(CanRenameSelectedItem))]
    private ServiceRowViewModel? _selectedRow;

    [ObservableProperty]
    private string _serviceName = string.Empty;

    [ObservableProperty]
    private string _nameEdit = string.Empty;

    /// <summary>Text that the items must contain to be shown; empty shows all.</summary>
    [ObservableProperty]
    private string _filterText = string.Empty;

    /// <summary>Number of items the filter leaves.</summary>
    [ObservableProperty]
    private int _shownCount;

    /// <summary>What was removed last, while it can still be undone; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUndo))]
    private string? _undoMessage;

    /// <summary>Creates the panel.</summary>
    public ServicePanelViewModel(ServiceWorkspace workspace, ShowController show, IUiDispatcher ui, Action<Exception> onError)
    {
        _ui = ui;
        _workspace = workspace;
        _show = show;
        _onError = onError;
    }

    /// <summary>The items.</summary>
    public ObservableCollection<ServiceRowViewModel> Items { get; } = [];

    /// <summary>All services, newest first.</summary>
    public ObservableCollection<ServiceSummary> Services { get; } = [];

    /// <summary>The services as rows of the source list (the same services as <see cref="Services"/>).</summary>
    public ObservableCollection<SourceRowViewModel> ServiceRows { get; } = [];

    /// <summary>Id of the open service, or null.</summary>
    public long? OpenServiceId => _outline?.ServiceId;

    /// <summary>How long a removal can be undone.</summary>
    public TimeSpan UndoDuration { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// True while a form outside this panel (the menu's "Rename service") is asking for a name in <see cref="NameEdit"/>: a
    /// typed name is then left alone when the service is rendered again.
    /// </summary>
    public bool IsPickerOpen { get; set; }

    /// <summary>
    /// Kept for callers that confirm a deletion themselves before <see cref="DeleteServiceCommand"/>. The command no longer asks:
    /// it deletes at once and offers Undo.
    /// </summary>
    public bool ConfirmingDelete { get; set; }

    /// <summary>True while the last removal can be undone.</summary>
    public bool HasUndo => UndoMessage is not null;

    /// <summary>True when the selected item is a song.</summary>
    public bool SelectedIsSong => SelectedRow?.Kind == ServiceItemKind.Song;

    /// <summary>True when the selected item has a title of its own.</summary>
    public bool CanRenameSelectedItem => SelectedRow?.CanRename == true;

    /// <summary>
    /// All selected rows (the list allows several). The view sets it; a selection made from code through
    /// <see cref="SelectedRow"/> wins when the two differ.
    /// </summary>
    public IReadOnlyList<ServiceRowViewModel> SelectedRows
    {
        // Never a row that the filter hides: what cannot be seen is not removed or moved along.
        get => SelectedRow is { } one && !_selectedRows.Contains(one)
            ? one.MatchesFilter ? [one] : []
            : SelectedRow is null ? [] : [.. _selectedRows.Where(r => r.MatchesFilter && Items.Contains(r))];
        set => _selectedRows = value ?? [];
    }

    /// <summary>Raised (UI thread) when the open service is another one than before.</summary>
    public event Action? OpenServiceChanged;

    /// <summary>Raised (UI thread) when a service could not be opened, with its id.</summary>
    public event Action<long>? OpenFailed;

    /// <summary>Renders the state (UI thread).</summary>
    public void Update(ShowState state)
    {
        _applying = true;
        try
        {
            if (!ReferenceEquals(state.Service, _outline))
            {
                long? before = _outline?.ServiceId;
                _outline = state.Service;
                Rebuild(state.Service);
                if (before != _outline?.ServiceId)
                {
                    MarkOpenService();
                    OpenServiceChanged?.Invoke();
                }
            }

            string? live = state.Live?.ItemId;
            foreach (ServiceRowViewModel row in Items)
            {
                row.IsLive = row.ItemId == live;
            }

            ServiceRowViewModel? selected = Items.FirstOrDefault(r => r.ItemId == state.SelectedItemId);
            if (!ReferenceEquals(selected, SelectedRow))
            {
                SelectedRow = selected;
            }
        }
        finally
        {
            _applying = false;
        }
    }

    partial void OnSelectedRowChanged(ServiceRowViewModel? value)
    {
        if (!_applying && value is not null && _show.State.SelectedItemId != value.ItemId)
        {
            _show.Execute(new ItemSelect(value.ItemId), CommandOrigin.Operator);
        }
    }

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        string filter = FilterText.Trim();
        int shown = 0;
        foreach (ServiceRowViewModel row in Items)
        {
            row.MatchesFilter = filter.Length == 0 || row.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
            shown += row.MatchesFilter ? 1 : 0;
        }

        ShownCount = shown;
    }

    private void Rebuild(ServiceOutline? outline)
    {
        ServiceName = outline?.Name ?? string.Empty;
        if (NameEdit.Length == 0 || !IsPickerOpen)
        {
            NameEdit = ServiceName;
        }
        var existing = Items.ToDictionary(r => r.ItemId);
        var rows = new List<ServiceRowViewModel>();
        int n = 1;
        foreach (OutlineItem item in outline?.Items ?? [])
        {
            if (!existing.TryGetValue(item.ItemId, out ServiceRowViewModel? row) || row.Kind != item.Kind || row.SlideCount != item.SlideCount || row.Problem != item.Problem)
            {
                row = new ServiceRowViewModel { ItemId = item.ItemId, Kind = item.Kind, SlideCount = item.SlideCount, Problem = item.Problem };
            }

            row.Number = n++;
            row.Title = item.Title;
            rows.Add(row);
        }

        // In place, so that rows that stay keep their place in the list control (selection, scroll position, a drag in progress).
        for (int i = Items.Count - 1; i >= 0; i--)
        {
            if (!rows.Contains(Items[i]))
            {
                Items.RemoveAt(i);
            }
        }

        for (int i = 0; i < rows.Count; i++)
        {
            int at = Items.IndexOf(rows[i]);
            if (at < 0)
            {
                Items.Insert(i, rows[i]);
            }
            else if (at != i)
            {
                Items.Move(at, i);
            }
        }

        ApplyFilter();
        foreach (SourceRowViewModel source in ServiceRows)
        {
            if (source.ServiceId == outline?.ServiceId)
            {
                source.Title = outline.Name;
                source.CountText = Count(outline.Items.Count);
            }
        }
    }

    private static string Count(int n) => n.ToString(System.Globalization.CultureInfo.CurrentCulture);

    private void MarkOpenService()
    {
        foreach (SourceRowViewModel row in ServiceRows)
        {
            row.IsOpen = row.ServiceId == OpenServiceId;
        }
    }

    /// <summary>Reads the list of services.</summary>
    public async Task RefreshServicesAsync()
    {
        // Refreshes can overlap (a change event and a command both ask for one): only the newest request may fill the list,
        // so an older answer that arrives late cannot put back a stale list.
        long request = Interlocked.Increment(ref _refreshRequest);
        IReadOnlyList<ServiceSummary> list = await _workspace.ListAsync().ConfigureAwait(false);
        _ui.Post(() =>
        {
            if (request == Interlocked.Read(ref _refreshRequest))
            {
                ReplaceServices(list);
            }
        });
    }

    /// <summary>Replaces the list of services (UI thread).</summary>
    public void ReplaceServices(IReadOnlyList<ServiceSummary> list)
    {
        Services.Clear();
        foreach (ServiceSummary s in list)
        {
            Services.Add(s);
        }

        var culture = System.Globalization.CultureInfo.GetCultureInfo(Loc.Language);
        var existing = ServiceRows.ToDictionary(r => r.ServiceId);
        for (int i = ServiceRows.Count - 1; i >= 0; i--)
        {
            if (list.All(s => s.Id != ServiceRows[i].ServiceId))
            {
                ServiceRows.RemoveAt(i);
            }
        }

        for (int i = 0; i < list.Count; i++)
        {
            ServiceSummary s = list[i];
            if (!existing.TryGetValue(s.Id, out SourceRowViewModel? row))
            {
                row = new SourceRowViewModel { Kind = SourceKind.Service, ServiceId = s.Id };
                ServiceRows.Insert(i, row);
            }
            else if (ServiceRows.IndexOf(row) is int at && at != i)
            {
                ServiceRows.Move(at, i);
            }

            row.Title = s.Name;
            row.Detail = s.Date.ToString("d MMM yyyy", culture);
            row.CountText = Count(s.Id == OpenServiceId && _outline is not null ? _outline.Items.Count : s.ItemCount);
        }

        MarkOpenService();
        if (_renameWhenListed is { } id && ServiceRows.FirstOrDefault(r => r.ServiceId == id) is { } fresh)
        {
            _renameWhenListed = null;
            BeginRenameService(fresh);
        }

        ServicesListed?.Invoke();
    }

    /// <summary>Raised (UI thread) after the list of services was read again.</summary>
    public event Action? ServicesListed;

    /// <summary>Opens a service. What is live stays on screen.</summary>
    public async Task OpenAsync(long id)
    {
        bool opened = false;
        try
        {
            opened = await _workspace.OpenAsync(id).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }

        if (!opened)
        {
            _ui.Post(() => OpenFailed?.Invoke(id));
        }
    }

    // ------------------------------------------------------------------ services

    /// <summary>
    /// Creates a service and opens it. It is named after <see cref="NameEdit"/> when a name was put there; otherwise it gets a
    /// default name and its row in the source list starts in rename, so that the name can be typed at once.
    /// </summary>
    [RelayCommand]
    private async Task NewServiceAsync()
    {
        bool named = !string.IsNullOrWhiteSpace(NameEdit) && NameEdit != ServiceName;
        string name = named ? NameEdit.Trim() : Loc.Get("Service.NewName");
        await RunAsync(async () =>
        {
            long id = await _workspace.CreateAsync(name).ConfigureAwait(false);
            if (!named)
            {
                _renameWhenListed = id;
            }

            await RefreshServicesAsync().ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Renames the open service to <see cref="NameEdit"/> when a name was put there; otherwise its row in the source list
    /// starts in rename.
    /// </summary>
    [RelayCommand]
    private async Task RenameServiceAsync()
    {
        if (string.IsNullOrWhiteSpace(NameEdit) || NameEdit == ServiceName)
        {
            if (ServiceRows.FirstOrDefault(r => r.ServiceId == OpenServiceId) is { } row)
            {
                BeginRenameService(row);
            }

            return;
        }

        await RunAsync(async () =>
        {
            await _workspace.RenameAsync(NameEdit).ConfigureAwait(false);
            await RefreshServicesAsync().ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>Starts typing a new name in the row of a service.</summary>
    [RelayCommand]
    private void BeginRenameService(SourceRowViewModel? row)
    {
        if (row is { Kind: SourceKind.Service })
        {
            foreach (SourceRowViewModel other in ServiceRows)
            {
                other.IsRenaming = false;
            }

            row.EditName = row.Title;
            row.IsRenaming = true;
        }
    }

    /// <summary>Stops typing without renaming.</summary>
    public static void CancelRename(SourceRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.IsRenaming = false;
    }

    /// <summary>Renames the service of a row to what was typed in it.</summary>
    public async Task CommitRenameAsync(SourceRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!row.IsRenaming)
        {
            return;
        }

        row.IsRenaming = false;
        string name = row.EditName.Trim();
        if (name.Length == 0 || name == row.Title)
        {
            return;
        }

        row.Title = name;
        await RunAsync(async () =>
        {
            await _workspace.RenameServiceAsync(row.ServiceId, name).ConfigureAwait(false);
            await RefreshServicesAsync().ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>Deletes the open service. No question is asked: the bar with Undo brings it back.</summary>
    [RelayCommand]
    private Task DeleteServiceAsync() => OpenServiceId is { } id ? DeleteServiceByIdAsync(id) : Task.CompletedTask;

    /// <summary>Deletes the service of a row of the source list. No question is asked: the bar with Undo brings it back.</summary>
    [RelayCommand]
    private Task DeleteServiceRowAsync(SourceRowViewModel? row) =>
        row is { Kind: SourceKind.Service } ? DeleteServiceByIdAsync(row.ServiceId) : Task.CompletedTask;

    private Task DeleteServiceByIdAsync(long id) => RunAsync(async () =>
    {
        DeletedService? deleted = await _workspace.DeleteServiceAsync(id, Loc.Get("Service.DefaultName")).ConfigureAwait(false);
        await RefreshServicesAsync().ConfigureAwait(false);
        if (deleted is not null)
        {
            OfferUndo(Loc.Format("Sources.Undo.ServiceDeleted", deleted.Service.Name), async () =>
            {
                await _workspace.RestoreServiceAsync(deleted).ConfigureAwait(false);
                await RefreshServicesAsync().ConfigureAwait(false);
            });
        }
    });

    // ------------------------------------------------------------------ items

    /// <summary>Removes the selected items. No question is asked: the bar with Undo puts them back.</summary>
    [RelayCommand]
    private Task RemoveSelectedAsync() => RemoveRowsAsync(SelectedRows);

    /// <summary>Removes rows. What is live stays on screen.</summary>
    public Task RemoveRowsAsync(IReadOnlyList<ServiceRowViewModel> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return Task.CompletedTask;
        }

        string message = rows.Count == 1 ? Loc.Format("Sources.Undo.Removed", rows[0].Title) : Loc.Format("Sources.Undo.RemovedMany", rows.Count);
        string[] ids = [.. rows.Select(r => r.ItemId)];
        return RunAsync(async () =>
        {
            RemovedItems? removed = await _workspace.RemoveItemsAsync(ids).ConfigureAwait(false);
            if (removed is not null)
            {
                OfferUndo(message, () => _workspace.RestoreItemsAsync(removed));
            }
        });
    }

    /// <summary>Moves the selected items one place up.</summary>
    [RelayCommand]
    private Task MoveUpAsync() => MoveSelectedAsync(-1);

    /// <summary>Moves the selected items one place down.</summary>
    [RelayCommand]
    private Task MoveDownAsync() => MoveSelectedAsync(1);

    private Task MoveSelectedAsync(int delta)
    {
        IReadOnlyList<ServiceRowViewModel> rows = SelectedRows;
        if (rows.Count == 0)
        {
            return Task.CompletedTask;
        }

        int first = rows.Min(Items.IndexOf);
        int last = rows.Max(Items.IndexOf);
        return MoveRowsToAsync(rows, delta < 0 ? first - 1 : last + 2);
    }

    /// <summary>Moves an item to a position (the number of the place it gets).</summary>
    public Task MoveToAsync(string itemId, int index) => RunAsync(() => _workspace.MoveItemToAsync(itemId, index));

    /// <summary>
    /// Moves rows, in their order, to before the row that is now at <paramref name="insertIndex"/> (the number of rows = to the
    /// end). What is live stays on screen.
    /// </summary>
    public Task MoveRowsToAsync(IReadOnlyList<ServiceRowViewModel> rows, int insertIndex)
    {
        ArgumentNullException.ThrowIfNull(rows);
        string[] ids = [.. rows.Select(r => r.ItemId)];
        return ids.Length == 0 ? Task.CompletedTask : RunAsync(() => _workspace.MoveItemsToAsync(ids, insertIndex));
    }

    /// <summary>Starts typing a new title in the row of the selected text or picture item.</summary>
    [RelayCommand]
    private void BeginRenameItem()
    {
        if (SelectedRow is { CanRename: true } row)
        {
            row.EditTitle = row.Title;
            row.IsRenaming = true;
        }
    }

    /// <summary>Gives the item of a row the title that was typed in it.</summary>
    public async Task CommitRenameItemAsync(ServiceRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!row.IsRenaming)
        {
            return;
        }

        row.IsRenaming = false;
        string title = row.EditTitle.Trim();
        if (title.Length > 0 && title != row.Title)
        {
            await RunAsync(() => _workspace.RenameItemAsync(row.ItemId, title)).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------------ undo

    /// <summary>
    /// Undoes the last removal while the bar is shown. Removals made shortly after each other are kept together: after this one
    /// the bar offers the one before it.
    /// </summary>
    [RelayCommand]
    private async Task UndoAsync()
    {
        Func<Task>? undo = null;
        lock (_undoLock)
        {
            if (_undos.Count > 0)
            {
                undo = _undos[^1].Undo;
                _undos.RemoveAt(_undos.Count - 1);
            }
        }

        ShowNewestUndo();
        if (undo is not null)
        {
            await RunAsync(undo).ConfigureAwait(false);
        }
    }

    /// <summary>Hides the bar; the removals stay.</summary>
    [RelayCommand]
    private void DismissUndo()
    {
        lock (_undoLock)
        {
            _undos.Clear();
        }

        ShowNewestUndo();
    }

    private void OfferUndo(string message, Func<Task> undo)
    {
        lock (_undoLock)
        {
            _undos.Add((message, undo));
        }

        ShowNewestUndo();
    }

    /// <summary>Shows the newest removal that can still be undone and starts its time; hides the bar when there is none.</summary>
    private void ShowNewestUndo()
    {
        long version;
        string? message;
        lock (_undoLock)
        {
            version = ++_undoVersion;
            message = _undos.Count > 0 ? _undos[^1].Message : null;
        }

        _ui.Post(() =>
        {
            lock (_undoLock)
            {
                // Only the newest state is shown: posts from different threads can arrive in another order.
                if (version == _undoVersion)
                {
                    UndoMessage = message;
                }
            }
        });
        if (message is null)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(UndoDuration).ConfigureAwait(false);
            lock (_undoLock)
            {
                if (version != _undoVersion)
                {
                    return;
                }

                _undos.Clear();
            }

            ShowNewestUndo();
        });
    }

    private async Task RunAsync(Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            _onError(ex);
        }
    }
}
