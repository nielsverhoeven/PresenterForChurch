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

/// <summary>The SERVICE panel: the items of the open service, and the service picker of the top bar.</summary>
public sealed partial class ServicePanelViewModel : ObservableObject
{
    private readonly ServiceWorkspace _workspace;
    private readonly ShowController _show;
    private readonly Action<Exception> _onError;
    private readonly IUiDispatcher _ui;
    private ServiceOutline? _outline;
    private bool _applying;

    [ObservableProperty]
    private ServiceRowViewModel? _selectedRow;

    [ObservableProperty]
    private string _serviceName = string.Empty;

    [ObservableProperty]
    private string _nameEdit = string.Empty;

    [ObservableProperty]
    private bool _confirmingDelete;

    [ObservableProperty]
    private bool _isPickerOpen;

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

    /// <summary>All services, for the picker.</summary>
    public ObservableCollection<ServiceSummary> Services { get; } = [];

    private long _refreshRequest;

    /// <summary>Renders the state (UI thread).</summary>
    public void Update(ShowState state)
    {
        _applying = true;
        try
        {
            if (!ReferenceEquals(state.Service, _outline))
            {
                _outline = state.Service;
                Rebuild(state.Service);
            }

            string? live = state.Live?.ItemId;
            foreach (ServiceRowViewModel row in Items)
            {
                row.IsLive = row.ItemId == live;
            }

            SelectedRow = Items.FirstOrDefault(r => r.ItemId == state.SelectedItemId);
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

    private void Rebuild(ServiceOutline? outline)
    {
        ServiceName = outline?.Name ?? string.Empty;
        if (NameEdit.Length == 0 || !IsPickerOpen)
        {
            NameEdit = ServiceName;
        }

        var existing = Items.ToDictionary(r => r.ItemId);
        Items.Clear();
        if (outline is null)
        {
            return;
        }

        int n = 1;
        foreach (OutlineItem item in outline.Items)
        {
            if (!existing.TryGetValue(item.ItemId, out ServiceRowViewModel? row) || row.Kind != item.Kind || row.SlideCount != item.SlideCount || row.Problem != item.Problem)
            {
                row = new ServiceRowViewModel { ItemId = item.ItemId, Kind = item.Kind, SlideCount = item.SlideCount, Problem = item.Problem };
            }

            row.Number = n++;
            row.Title = item.Title;
            Items.Add(row);
        }
    }

    /// <summary>Reads the list of services for the picker.</summary>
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

    /// <summary>Replaces the picker list (UI thread).</summary>
    public void ReplaceServices(IReadOnlyList<ServiceSummary> list)
    {
        Services.Clear();
        foreach (ServiceSummary s in list)
        {
            Services.Add(s);
        }
    }

    /// <summary>Opens a service.</summary>
    public async Task OpenAsync(long id)
    {
        try
        {
            await _workspace.OpenAsync(id).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            _onError(ex);
        }
    }

    /// <summary>Creates a service named after <see cref="NameEdit"/> (or a default name).</summary>
    [RelayCommand]
    private async Task NewServiceAsync()
    {
        string name = string.IsNullOrWhiteSpace(NameEdit) || NameEdit == ServiceName ? Loc.Get("Service.NewName") : NameEdit.Trim();
        await RunAsync(async () =>
        {
            await _workspace.CreateAsync(name).ConfigureAwait(false);
            await RefreshServicesAsync().ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>Renames the open service to <see cref="NameEdit"/>.</summary>
    [RelayCommand]
    private async Task RenameServiceAsync()
    {
        if (string.IsNullOrWhiteSpace(NameEdit))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _workspace.RenameAsync(NameEdit).ConfigureAwait(false);
            await RefreshServicesAsync().ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>Deletes the open service after a second confirming click.</summary>
    [RelayCommand]
    private async Task DeleteServiceAsync()
    {
        if (!ConfirmingDelete)
        {
            ConfirmingDelete = true;
            return;
        }

        ConfirmingDelete = false;
        await RunAsync(async () =>
        {
            await _workspace.DeleteCurrentAsync(Loc.Get("Service.DefaultName")).ConfigureAwait(false);
            await RefreshServicesAsync().ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>Removes the selected item.</summary>
    [RelayCommand]
    private async Task RemoveSelectedAsync()
    {
        if (SelectedRow is { } row)
        {
            await RunAsync(() => _workspace.RemoveItemAsync(row.ItemId)).ConfigureAwait(false);
        }
    }

    /// <summary>Moves the selected item up.</summary>
    [RelayCommand]
    private async Task MoveUpAsync()
    {
        if (SelectedRow is { } row)
        {
            await RunAsync(() => _workspace.MoveItemAsync(row.ItemId, -1)).ConfigureAwait(false);
        }
    }

    /// <summary>Moves the selected item down.</summary>
    [RelayCommand]
    private async Task MoveDownAsync()
    {
        if (SelectedRow is { } row)
        {
            await RunAsync(() => _workspace.MoveItemAsync(row.ItemId, 1)).ConfigureAwait(false);
        }
    }

    /// <summary>Moves an item to a position (drag and drop).</summary>
    public Task MoveToAsync(string itemId, int index) => RunAsync(() => _workspace.MoveItemToAsync(itemId, index));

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
