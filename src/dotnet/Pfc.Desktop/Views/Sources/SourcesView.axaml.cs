// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Pfc.Desktop.Resources;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views.Sources;

/// <summary>
/// The source panel of the main window (work package UX2): the sources above, the contents of the chosen source below.
/// This file holds what only a view can do: keys inside the lists, focus, typing a name in a row and dragging rows.
/// </summary>
public sealed partial class SourcesView : UserControl
{
    private const double DragThreshold = 6;
    private const string DropClass = "drop";

    private MainViewModel? _vm;
    private SourcesViewModel? _sources;

    // A drag in progress: rows of the service (to reorder) or songs (to drop on a service).
    private ListBox? _dragList;
    private Point _dragStart;
    private object? _pressedRow;
    private object[] _pressSelection = [];
    private object[] _dragRows = [];
    private bool _dragging;
    private int _dropIndex = -1;
    private ListBoxItem? _dropTarget;
    private bool _focusSongsWhenListed;
    private bool _focusItemsWhenRemoved;
    private bool _deleteHeld;
    private string[] _movedItemIds = [];
    private SourceRowViewModel? _rightPressedService;

    /// <summary>Creates the view.</summary>
    public SourcesView()
    {
        InitializeComponent();
        // Before the list itself: it uses Enter to select the one row that has the focus.
        ServiceList.AddHandler(KeyDownEvent, OnServiceListKeyDown, RoutingStrategies.Tunnel);
        ServiceList.SelectionChanged += (_, _) => _vm?.ServicePanel.SelectedRows = [.. ServiceList.SelectedItems!.OfType<ServiceRowViewModel>().OrderBy(r => r.Number)];
        SongList.SelectionChanged += (_, _) => _vm?.Library.SelectedSongs = [.. InListOrder(SongList.SelectedItems!.OfType<SongRowViewModel>())];
        SongList.PropertyChanged += (_, e) =>
        {
            if (e.Property == ItemsControl.ItemsSourceProperty && _focusSongsWhenListed)
            {
                _focusSongsWhenListed = false;
                Dispatcher.UIThread.Post(FocusContentsList, DispatcherPriority.Loaded);
            }
        };
        SongList.DoubleTapped += OnSongDoubleTapped;
        SongList.AddHandler(KeyDownEvent, OnSongListKeyDown, RoutingStrategies.Tunnel);
        // The button switches itself off once the text is added; the cursor goes back to the title for the next one.
        AddTextButton.Click += (_, _) => Dispatcher.UIThread.Post(() => TextTitleBox.Focus(), DispatcherPriority.Loaded);
        SearchBox.KeyDown += OnFilterKeyDown;
        ServiceSourceList.AddHandler(KeyDownEvent, OnSourceListKeyDown, RoutingStrategies.Tunnel);
        LibrarySourceList.AddHandler(KeyDownEvent, OnSourceListKeyDown, RoutingStrategies.Tunnel);
        ServiceSourceList.AddHandler(PointerPressedEvent, OnServiceSourcePressed, RoutingStrategies.Tunnel);
        ServiceSourceList.AddHandler(ContextRequestedEvent, OnServiceMenuRequested, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => _deleteHeld &= e.Key != Key.Delete, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(RenameBox.CommittedEvent, OnRenameCommitted);
        AddHandler(RenameBox.CancelledEvent, OnRenameCancelled);
        foreach (ListBox list in new[] { ServiceList, SongList })
        {
            list.AddHandler(PointerPressedEvent, OnDragPressed, RoutingStrategies.Tunnel);
            list.AddHandler(PointerMovedEvent, OnDragMoved, RoutingStrategies.Bubble, handledEventsToo: true);
            list.AddHandler(PointerReleasedEvent, OnDragReleased, RoutingStrategies.Bubble, handledEventsToo: true);
            list.AddHandler(PointerCaptureLostEvent, (_, _) => EndDrag(), RoutingStrategies.Bubble, handledEventsToo: true);
            list.AddHandler(KeyDownEvent, OnDragKeyDown, RoutingStrategies.Tunnel);
            list.KeyDown += OnContentsTab;
        }

        // Pictures from outside the application, dropped anywhere on the panel.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnFilesOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => HideDropFeedback());
        AddHandler(DragDrop.DropEvent, OnFilesDropped);

        DataContextChanged += (_, _) => Attach();
    }

    /// <summary>True while rows are being dragged.</summary>
    public bool IsDragging => _dragging;

    private void Attach()
    {
        if (_sources is not null)
        {
            _sources.FocusRequested -= OnFocusRequested;
        }

        if (_vm is not null)
        {
            _vm.ServicePanel.Items.CollectionChanged -= OnItemsChanged;
        }

        _vm = DataContext as MainViewModel;
        _sources = _vm?.Sources;
        if (_sources is not null)
        {
            _sources.FocusRequested += OnFocusRequested;
        }

        if (_vm is not null)
        {
            _vm.ServicePanel.Items.CollectionChanged += OnItemsChanged;
        }
    }

    private void OnItemsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (_movedItemIds.Length > 0 && e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
        {
            // Rows moved with the keyboard stay selected and keep the focus, so that the next Alt+arrow moves them on.
            string[] ids = _movedItemIds;
            _movedItemIds = [];
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (_vm is null || _sources?.IsServiceChosen != true)
                    {
                        return;
                    }

                    ServiceRowViewModel[] rows = [.. _vm.ServicePanel.Items.Where(r => ids.Contains(r.ItemId))];
                    if (rows.Length == 0)
                    {
                        return;
                    }

                    ServiceList.SelectedItems!.Clear();
                    foreach (ServiceRowViewModel row in rows)
                    {
                        ServiceList.SelectedItems.Add(row);
                    }

                    (ServiceList.ContainerFromItem(rows[0]) ?? ServiceList).Focus(NavigationMethod.Directional);
                },
                DispatcherPriority.Loaded);
        }
        else if (_focusItemsWhenRemoved && e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove)
        {
            _focusItemsWhenRemoved = false;
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (_sources?.IsServiceChosen == true)
                    {
                        FocusContentsList();
                    }
                },
                DispatcherPriority.Loaded);
        }
    }

    /// <summary>A right click on a service asks for its menu; it does not choose the row, so the service is not opened.</summary>
    private void OnServiceSourcePressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(ServiceSourceList).Properties.IsRightButtonPressed && e.Source is not TextBox
            && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true)?.DataContext is SourceRowViewModel row)
        {
            _rightPressedService = row;
            e.Handled = true;
        }
    }

    private void OnServiceMenuRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_sources is not null)
        {
            _sources.MenuService = _rightPressedService ?? _sources.SelectedService;
        }

        _rightPressedService = null;
    }

    private IEnumerable<SongRowViewModel> InListOrder(IEnumerable<SongRowViewModel> rows)
    {
        SongRowViewModel[] chosen = [.. rows];
        if (chosen.Length < 2 || _vm is null)
        {
            return chosen;
        }

        var set = chosen.ToHashSet();
        return _vm.Library.Songs.Where(set.Contains);
    }

    // ------------------------------------------------------------------ focus

    private void OnFocusRequested(SourceFocus target)
    {
        // After the layout pass: the control may have become visible in this same turn.
        Dispatcher.UIThread.Post(
            () =>
            {
                if (_sources is null)
                {
                    return;
                }

                if (target == SourceFocus.Filter)
                {
                    SearchBox.Focus();
                    SearchBox.SelectAll();
                }
                else if (_sources.IsTextsChosen)
                {
                    TextTitleBox.Focus();
                }
                else if (_sources.IsPicturesChosen)
                {
                    AddImageButton.Focus();
                }
                else
                {
                    FocusContentsList();
                }
            },
            DispatcherPriority.Loaded);
    }

    private void FocusContentsList()
    {
        ListBox list = _sources?.IsSongsChosen == true ? SongList : ServiceList;
        if (list.SelectedIndex < 0 && list.ItemCount > 0)
        {
            list.SelectedIndex = 0;
        }

        if (list.SelectedIndex >= 0 && list.ContainerFromIndex(list.SelectedIndex) is { } row)
        {
            row.Focus(NavigationMethod.Directional);
        }
        else
        {
            list.Focus();
        }
    }

    private static void FocusRow(ListBox list, int index)
    {
        list.SelectedIndex = index;
        Dispatcher.UIThread.Post(() => (list.ContainerFromIndex(index) ?? list).Focus(NavigationMethod.Directional), DispatcherPriority.Loaded);
    }

    // ------------------------------------------------------------------ keys

    /// <summary>The two source lists act as one: down on the last service goes to the library, up on its first row goes back.</summary>
    private void OnSourceListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null || e.Source is TextBox)
        {
            return;
        }

        bool services = ReferenceEquals(sender, ServiceSourceList);
        if (e.KeyModifiers == KeyModifiers.None)
        {
            if (services && e.Key == Key.Down && ServiceSourceList.SelectedIndex == ServiceSourceList.ItemCount - 1 && LibrarySourceList.ItemCount > 0)
            {
                FocusRow(LibrarySourceList, 0);
                e.Handled = true;
            }
            else if (!services && e.Key == Key.Up && LibrarySourceList.SelectedIndex <= 0 && ServiceSourceList.ItemCount > 0)
            {
                FocusRow(ServiceSourceList, ServiceSourceList.ItemCount - 1);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                // Enter goes on to the contents of the chosen source.
                OnFocusRequested(SourceFocus.Contents);
                e.Handled = true;
            }
            else if (services && e.Key == Key.Delete && _vm.Sources.SelectedService is { } row)
            {
                _vm.ServicePanel.DeleteServiceRowCommand.Execute(row);
                e.Handled = true;
            }
        }
    }

    private void OnServiceListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null || e.Source is TextBox)
        {
            return;
        }

        if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None && _deleteHeld)
        {
            // A key that is held down removes one selection, not row after row.
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None)
        {
            _deleteHeld = true;

            // The row that has the focus is about to go; the focus stays in the list, so that Tab still leads to Undo.
            _focusItemsWhenRemoved = true;
            _vm.ServicePanel.RemoveSelectedCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Up)
        {
            _movedItemIds = [.. _vm.ServicePanel.SelectedRows.Select(r => r.ItemId)];
            _vm.ServicePanel.MoveUpCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Down)
        {
            _movedItemIds = [.. _vm.ServicePanel.SelectedRows.Select(r => r.ItemId)];
            _vm.ServicePanel.MoveDownCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _vm.ServicePanel.SelectedRow is { } row)
        {
            // Enter selects the item in the grid without putting anything live.
            _vm.Execute(new Pfc.Show.ItemSelect(row.ItemId));
            e.Handled = true;
        }
    }

    /// <summary>
    /// Tab from the contents goes to Undo while it is offered, otherwise to the filter. (Left to itself the window finds no
    /// next stop after these lists, because the other list in the same place is hidden.)
    /// </summary>
    private void OnContentsTab(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.None && e.Source is not TextBox)
        {
            (UndoBar.IsVisible ? (Control)UndoButton : SearchBox).Focus(NavigationMethod.Tab);
            e.Handled = true;
        }
    }

    private void OnSongListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            AddSelectedSongs();
            e.Handled = true;
        }
    }

    private void OnSongDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_vm is not null && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true)?.DataContext is SongRowViewModel row)
        {
            _vm.Library.AddSongCommand.Execute(row);
        }
    }

    /// <summary>From the filter field the arrows walk through the contents, and Enter adds the selected song.</summary>
    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null || _sources is null)
        {
            return;
        }

        ListBox list = _sources.IsSongsChosen ? SongList : ServiceList;
        if (e.Key is Key.Down or Key.Up && e.KeyModifiers == KeyModifiers.None && list.ItemCount > 0 && (_sources.IsSongsChosen || _sources.IsServiceChosen))
        {
            int step = e.Key == Key.Down ? 1 : -1;
            int index = list.SelectedIndex;
            do
            {
                index += step;
            }
            while (index >= 0 && index < list.ItemCount && list.Items[index] is ServiceRowViewModel { MatchesFilter: false });

            if (index >= 0 && index < list.ItemCount)
            {
                list.SelectedIndex = index;
                list.ScrollIntoView(index);
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _sources.IsSongsChosen)
        {
            AddSelectedSongs();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            // Emptying the filter lists the songs again; the row that gets the focus now would be gone by then.
            _focusSongsWhenListed = _sources.IsSongsChosen && !string.IsNullOrEmpty(_sources.FilterText);
            _sources.FilterText = string.Empty;
            FocusContentsList();
            e.Handled = true;
        }
    }

    private void AddSelectedSongs() => _vm?.Library.AddSongCommand.Execute(null);

    // ------------------------------------------------------------------ typing a name in a row

    private void OnRenameCommitted(object? sender, RoutedEventArgs e)
    {
        // Before the field disappears: afterwards it no longer knows that it had the focus.
        ListBoxItem? row = FocusedRowOf(e);
        switch ((e.Source as Control)?.DataContext)
        {
            case SourceRowViewModel service when _vm is not null:
                _ = _vm.ServicePanel.CommitRenameAsync(service);
                break;
            case ServiceRowViewModel item when _vm is not null:
                _ = _vm.ServicePanel.CommitRenameItemAsync(item);
                break;
        }

        row?.Focus();
    }

    private void OnRenameCancelled(object? sender, RoutedEventArgs e)
    {
        ListBoxItem? row = FocusedRowOf(e);
        switch ((e.Source as Control)?.DataContext)
        {
            case SourceRowViewModel service:
                ServicePanelViewModel.CancelRename(service);
                break;
            case ServiceRowViewModel item:
                item.IsRenaming = false;
                break;
        }

        row?.Focus();
    }

    /// <summary>
    /// The row of the field, when the field has the focus: the focus goes back to that row when the field disappears, so that
    /// the paging keys work again at once.
    /// </summary>
    private static ListBoxItem? FocusedRowOf(RoutedEventArgs e) =>
        e.Source is RenameBox { IsFocused: true } box ? box.FindAncestorOfType<ListBoxItem>() : null;

    // ------------------------------------------------------------------ dragging

    private void OnDragPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not ListBox list || !e.GetCurrentPoint(list).Properties.IsLeftButtonPressed || e.Source is TextBox
            || (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true)?.DataContext is not { } row)
        {
            _dragList = null;
            return;
        }

        // Before the list changes its selection: pressing on one of several selected rows drags them all.
        _dragList = list;
        _dragStart = e.GetPosition(this);
        _pressedRow = row;
        _pressSelection = [.. list.SelectedItems!.Cast<object>()];
    }

    private void OnDragMoved(object? sender, PointerEventArgs e)
    {
        if (_dragList is null || _vm is null || !ReferenceEquals(sender, _dragList) || _pressedRow is null)
        {
            return;
        }

        Point now = e.GetPosition(this);
        if (!_dragging)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                _dragList = null;
                return;
            }

            if (Math.Abs(now.X - _dragStart.X) < DragThreshold && Math.Abs(now.Y - _dragStart.Y) < DragThreshold)
            {
                return;
            }

            _dragging = true;
            _dragRows = _pressSelection.Length > 1 && _pressSelection.Contains(_pressedRow) ? _pressSelection : [_pressedRow];
            if (_dragRows.Length > 1)
            {
                // Pressing made the list select the one row; the drag is about all of them.
                _dragList.SelectedItems!.Clear();
                foreach (object row in _dragRows)
                {
                    _dragList.SelectedItems.Add(row);
                }
            }

            e.Pointer.Capture(_dragList);
            DragBadgeText.Text = _dragRows.Length > 1
                ? _dragRows.Length.ToString(System.Globalization.CultureInfo.CurrentCulture)
                : (_dragRows[0] as ServiceRowViewModel)?.Title ?? (_dragRows[0] as SongRowViewModel)?.Title;
            DragBadge.IsVisible = true;
        }

        PlaceDragBadge(now);
        if (ReferenceEquals(_dragList, ServiceList))
        {
            ShowDropLine(e.GetPosition(ServiceList));
        }
        else
        {
            ShowDropTarget(now);
        }
    }

    /// <summary>Rows of the service: a line shows between which rows they will land.</summary>
    private void ShowDropLine(Point inList)
    {
        _dropIndex = -1;
        double y = double.NaN;
        ListBoxItem[] rows = [.. ServiceList.GetVisualDescendants().OfType<ListBoxItem>().Where(r => r.IsVisible).OrderBy(r => ServiceList.IndexFromContainer(r))];
        foreach (ListBoxItem row in rows)
        {
            Point? top = row.TranslatePoint(default, ServiceList);
            if (top is null)
            {
                continue;
            }

            int index = ServiceList.IndexFromContainer(row);
            if (inList.Y < top.Value.Y + (row.Bounds.Height / 2))
            {
                _dropIndex = index;
                y = top.Value.Y;
                break;
            }

            _dropIndex = index + 1;
            y = top.Value.Y + row.Bounds.Height;
        }

        if (_dropIndex < 0 || ServiceList.TranslatePoint(new Point(0, y), this) is not { } at)
        {
            DropLine.IsVisible = false;
            return;
        }

        DropLine.Width = ServiceList.Bounds.Width;
        Canvas.SetLeft(DropLine, at.X);
        Canvas.SetTop(DropLine, at.Y - 1);
        DropLine.IsVisible = true;
    }

    /// <summary>Songs: the service under the pointer is outlined; that is where they will be added.</summary>
    private void ShowDropTarget(Point here)
    {
        ListBoxItem? target = null;
        foreach (ListBoxItem row in ServiceSourceList.GetVisualDescendants().OfType<ListBoxItem>())
        {
            if (row.TranslatePoint(default, this) is { } top && new Rect(top, row.Bounds.Size).Contains(here)
                && SourceScroll.TranslatePoint(default, this) is { } scrollTop && new Rect(scrollTop, SourceScroll.Bounds.Size).Contains(here))
            {
                target = row;
                break;
            }
        }

        if (!ReferenceEquals(target, _dropTarget))
        {
            _dropTarget?.Classes.Remove(DropClass);
            target?.Classes.Add(DropClass);
            _dropTarget = target;
        }
    }

    private void OnDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_dragging || _vm is null || _dragList is null)
        {
            _dragList = null;
            return;
        }

        if (ReferenceEquals(_dragList, ServiceList))
        {
            ServiceRowViewModel[] rows = [.. _dragRows.OfType<ServiceRowViewModel>().OrderBy(r => r.Number)];
            if (_dropIndex >= 0 && rows.Length > 0)
            {
                _ = _vm.ServicePanel.MoveRowsToAsync(rows, _dropIndex);
            }
        }
        else if (_dropTarget?.DataContext is SourceRowViewModel { Kind: SourceKind.Service } service)
        {
            SongRowViewModel[] songs = [.. InListOrder(_dragRows.OfType<SongRowViewModel>())];
            _ = _vm.Library.AddSongsAsync(songs, service.ServiceId);
        }

        e.Pointer.Capture(null);
        EndDrag();
        e.Handled = true;
    }

    private void OnDragKeyDown(object? sender, KeyEventArgs e)
    {
        if (_dragging && e.Key == Key.Escape)
        {
            EndDrag();
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ pictures from outside the application

    /// <summary>
    /// Files over the panel: over the items of the service a line shows where they will land, over a service in the source list
    /// that service is outlined, and anywhere else they go to the end of the open service. The badge names the service.
    /// </summary>
    private void OnFilesOver(object? sender, DragEventArgs e)
    {
        if (!DroppedFiles.Accept(e) || _vm is null)
        {
            HideDropFeedback();
            return;
        }

        Point here = e.GetPosition(this);
        ShowDropTarget(here);
        if (_dropTarget is null && ServiceList.IsVisible && new Rect(ServiceList.Bounds.Size).Contains(e.GetPosition(ServiceList)))
        {
            ShowDropLine(e.GetPosition(ServiceList));
        }
        else
        {
            _dropIndex = -1;
            DropLine.IsVisible = false;
        }

        DragBadgeText.Text = Loc.Format("Sources.Drop.AddTo", (_dropTarget?.DataContext as SourceRowViewModel)?.Title ?? _vm.ServicePanel.ServiceName);
        DragBadge.IsVisible = true;
        PlaceDragBadge(here);
    }

    private void OnFilesDropped(object? sender, DragEventArgs e)
    {
        // The last move and the drop can be at different places.
        OnFilesOver(sender, e);
        long? service = (_dropTarget?.DataContext as SourceRowViewModel)?.ServiceId;
        string? before = _dropIndex >= 0 && _dropIndex < ServiceList.ItemCount ? (ServiceList.Items[_dropIndex] as ServiceRowViewModel)?.ItemId : null;
        HideDropFeedback();
        if (_vm is not null && DroppedFiles.Paths(e) is { Count: > 0 } paths)
        {
            _ = _vm.Library.AddPicturesAsync(paths, before, service);
        }
    }

    private void PlaceDragBadge(Point here)
    {
        // The panel is narrow: the badge moves to the left rather than being cut off.
        DragBadge.Measure(Size.Infinity);
        Canvas.SetLeft(DragBadge, Math.Clamp(here.X + 14, 0, Math.Max(0, Bounds.Width - DragBadge.DesiredSize.Width - 4)));
        Canvas.SetTop(DragBadge, here.Y + 12);
    }

    private void EndDrag()
    {
        _dragging = false;
        _dragList = null;
        _pressedRow = null;
        _dragRows = [];
        _pressSelection = [];
        HideDropFeedback();
    }

    private void HideDropFeedback()
    {
        _dropIndex = -1;
        _dropTarget?.Classes.Remove(DropClass);
        _dropTarget = null;
        DropLine.IsVisible = false;
        DragBadge.IsVisible = false;
    }
}
