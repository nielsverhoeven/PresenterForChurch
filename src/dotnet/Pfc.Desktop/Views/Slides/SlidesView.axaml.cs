// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Pfc.Desktop.Controls;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views.Slides;

/// <summary>
/// The Show workspace: title strip, arrangement bar and the slides as a grid, as text or as a list (work package UX3).
/// The code-behind does what belongs to the view only: which template shows the slides, scrolling the live slide into sight,
/// the menus that are built from the song, and dragging the chips of the arrangement.
/// </summary>
public sealed partial class SlidesView : UserControl
{
    private const double DragThreshold = 6;
    private readonly MenuItem _menuLive;
    private readonly MenuItem _menuPreview;
    private readonly MenuItem _menuEdit;
    private readonly MenuItem _menuCopy;
    private readonly MenuFlyout _arrangementMenu;
    private readonly MenuFlyout _addMenu;
    private readonly Flyout _saveFlyout;
    private MainViewModel? _vm;
    private SlideTileViewModel? _menuTile;
    private int _dragFrom = -1;
    private Point _dragStart;
    private bool _dragging;
    private string? _scrolledTo;

    /// <summary>Creates the view.</summary>
    public SlidesView()
    {
        InitializeComponent();
        TileSize.Minimum = UiPreferences.MinTileWidth;
        TileSize.Maximum = UiPreferences.MaxTileWidth;
        ViewGrid.Click += (_, _) => SetView(SlideViews.Grid);
        ViewText.Click += (_, _) => SetView(SlideViews.Text);
        ViewList.Click += (_, _) => SetView(SlideViews.List);
        DataContextChanged += (_, _) => Attach();

        _menuLive = Item("Slides.Menu.PutLive", tile => _vm?.Grid.PutLive(tile));
        _menuPreview = Item("Slides.Menu.Preview", tile => _vm?.Grid.Preview(tile));
        _menuEdit = Item("Slides.Menu.EditSection", EditSection);
        _menuCopy = Item("Slides.Menu.CopyText", tile => _ = CopyTextAsync(tile.Text));
        // A flyout, not a context menu: the click that closes it is not passed on to the slide under it, which would go live.
        SlideItems.ContextFlyout = new MenuFlyout { ItemsSource = new object[] { _menuLive, _menuPreview, new Separator(), _menuEdit, _menuCopy } };
        SlideItems.AddHandler(ContextRequestedEvent, OnSlideMenuRequested, RoutingStrategies.Tunnel);

        _arrangementMenu = (MenuFlyout)ArrangementPicker.Flyout!;
        _addMenu = (MenuFlyout)AddButton.Flyout!;
        _saveFlyout = (Flyout)SaveButton.Flyout!;
        _arrangementMenu.Opening += (_, _) => FillArrangementMenu();
        _addMenu.Opening += (_, _) => FillAddMenu();
        _saveFlyout.Opened += (_, _) =>
        {
            SaveName.Focus();
            SaveName.SelectAll();
        };
        // Save first, then close: closing takes the data context away from what is in the flyout.
        SaveConfirm.Click += (_, _) => SaveAndClose();
        SaveName.KeyDown += OnSaveNameKeyDown;
        // Keys pressed in a flyout or a menu do not pass the window: the output keys are handed on from here.
        SavePanel.AddHandler(KeyDownEvent, OnPopupKeyDown, RoutingStrategies.Tunnel);
        foreach (MenuItem item in ((MenuFlyout)SequenceList.ContextFlyout!).Items.OfType<MenuItem>())
        {
            item.AddHandler(KeyDownEvent, OnPopupKeyDown, RoutingStrategies.Tunnel);
        }

        SequenceList.AddHandler(PointerPressedEvent, OnChipPressed, RoutingStrategies.Tunnel);
        SequenceList.AddHandler(PointerMovedEvent, OnChipMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        SequenceList.AddHandler(PointerReleasedEvent, OnChipReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        SequenceList.AddHandler(PointerCaptureLostEvent, (_, _) => EndDrag(), RoutingStrategies.Bubble, handledEventsToo: true);
        SequenceList.AddHandler(PointerWheelChangedEvent, OnChipWheel, RoutingStrategies.Tunnel);
        SequenceList.AddHandler(KeyDownEvent, OnChipKeyDown, RoutingStrategies.Tunnel);
        SequenceList.GotFocus += OnChipsGotFocus;

        // Pictures from outside the application go to the end of the open service; nothing goes live.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnFilesOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => DropHint.IsVisible = false);
        AddHandler(DragDrop.DropEvent, OnFilesDropped);
        ApplyView();
    }

    /// <summary>Copies text to the clipboard; a test replaces it to see what was copied.</summary>
    internal Func<string, Task>? CopyTextOverride { get; set; }

    private ArrangementEditorViewModel? Arrangement => _vm?.Grid.Arrangement;

    private void OnFilesOver(object? sender, DragEventArgs e)
    {
        DropHint.IsVisible = DroppedFiles.Accept(e) && _vm is not null;
        DropHintText.Text = Loc.Format("Slides.Drop.Pictures", _vm?.ServicePanel.ServiceName ?? string.Empty);
    }

    private void OnFilesDropped(object? sender, DragEventArgs e)
    {
        DropHint.IsVisible = false;
        if (DroppedFiles.Accept(e) && _vm is not null && DroppedFiles.Paths(e) is { Count: > 0 } paths)
        {
            _ = _vm.Library.AddPicturesAsync(paths);
        }
    }

    private void Attach()
    {
        if (_vm is not null)
        {
            _vm.Grid.PropertyChanged -= OnGridChanged;
        }

        _vm = DataContext as MainViewModel;
        if (_vm is not null)
        {
            _vm.Grid.PropertyChanged += OnGridChanged;
        }

        ApplyView();
    }

    private void OnGridChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SlideGridViewModel.SlideView):
                ApplyView();
                ScrollToLive(always: true);
                break;
            case nameof(SlideGridViewModel.LiveTile):
                ScrollToLive(always: false);
                break;
        }
    }

    // ------------------------------------------------------------------ views

    private void SetView(string view)
    {
        _vm?.Grid.SetSlideViewCommand.Execute(view);
        ApplyView();
    }

    private void ApplyView()
    {
        string view = _vm?.Grid.SlideView ?? SlideViews.Grid;
        ViewGrid.IsChecked = view == SlideViews.Grid;
        ViewText.IsChecked = view == SlideViews.Text;
        ViewList.IsChecked = view == SlideViews.List;
        // The slider sizes the tiles of the grid; the other two views have one size.
        TileSize.IsEnabled = view == SlideViews.Grid;
        string panel = view == SlideViews.Grid ? "WrapItems" : "StackItems";
        string template = view == SlideViews.Grid ? "GridTile" : view == SlideViews.Text ? "TextRow" : "ListRow";
        if (Resources[panel] is ITemplate<Panel?> items && !ReferenceEquals(SlideItems.ItemsPanel, items))
        {
            SlideItems.ItemsPanel = items;
        }

        if (Resources[template] is IDataTemplate row && !ReferenceEquals(SlideItems.ItemTemplate, row))
        {
            SlideItems.ItemTemplate = row;
        }
    }

    /// <summary>
    /// Scrolls the live slide into sight when it changed (a phone paging on, the keyboard, another item). A slide that is
    /// already in sight does not move, and nothing moves while the live slide stays the same, so the operator can look ahead.
    /// </summary>
    private void ScrollToLive(bool always)
    {
        // The tiles are made again whenever the service is edited: only another slide counts as a change.
        string? key = _vm?.Grid.LiveTile is { } live ? live.ItemId + "/" + live.Index.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        bool changed = key != _scrolledTo;
        _scrolledTo = key;
        if (key is null || !(changed || always))
        {
            return;
        }

        // After the layout pass: right after the item changed the tiles do not exist yet.
        Dispatcher.UIThread.Post(
            () =>
            {
                if (_vm?.Grid.LiveTile is { } tile && SlideItems.ContainerFromIndex(tile.Index) is { } container)
                {
                    container.BringIntoView();
                }
            },
            DispatcherPriority.Loaded);
    }

    // ------------------------------------------------------------------ slide menu

    private MenuItem Item(string key, Action<SlideTileViewModel> action)
    {
        MenuItem item = TextItem(Loc.Get(key));
        item.Click += (_, _) =>
        {
            if (_menuTile is { } tile)
            {
                action(tile);
            }
        };
        return item;
    }

    /// <summary>
    /// A menu item whose text is shown as it is (a plain header would read an underscore in a name as an access key), with
    /// its name for screen readers and the output keys handed on.
    /// </summary>
    private MenuItem TextItem(string text)
    {
        var item = new MenuItem { Header = new TextBlock { Text = text } };
        Avalonia.Automation.AutomationProperties.SetName(item, text);
        item.AddHandler(KeyDownEvent, OnPopupKeyDown, RoutingStrategies.Tunnel);
        return item;
    }

    /// <summary>F1 to F4 and Take work from anywhere: also from the name box of the save flyout and from an open menu.</summary>
    private void OnPopupKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null || e.Handled)
        {
            return;
        }

        KeyAction action = KeyMap.Map(e.Key, e.KeyModifiers, FocusKind.TextInput, _vm.PreviewMode);
        if (action.Command is KeyCommand.Blank or KeyCommand.Logo or KeyCommand.ClearText or KeyCommand.ClearAll or KeyCommand.Take)
        {
            _vm.Handle(action);
            e.Handled = true;
        }
    }

    private void OnSlideMenuRequested(object? sender, ContextRequestedEventArgs e)
    {
        _menuTile = (e.Source as StyledElement)?.DataContext as SlideTileViewModel;
        if (_menuTile is null || _vm is null)
        {
            // Not on a slide: no menu.
            e.Handled = true;
            return;
        }

        PrepareSlideMenu(_menuTile);
    }

    /// <summary>Sets the slide the menu is for and shows the items that apply to it. Returns the items that are offered.</summary>
    internal IReadOnlyList<MenuItem> PrepareSlideMenu(SlideTileViewModel tile)
    {
        _menuTile = tile;
        // Nothing dead: the preview only exists in preview mode, a section only in a song, text only on a slide that has some.
        _menuPreview.IsVisible = _vm?.Grid.CanPreview == true;
        _menuEdit.IsVisible = _vm?.Grid.CanEditSong == true;
        _menuCopy.IsVisible = tile.Text.Length > 0;
        return [.. new[] { _menuLive, _menuPreview, _menuEdit, _menuCopy }.Where(i => i.IsVisible)];
    }

    private void EditSection(SlideTileViewModel tile)
    {
        if (_vm is { } vm && vm.EditSelectedSongCommand.CanExecute(null))
        {
            vm.Grid.SectionToEdit = tile.Label;
            vm.EditSelectedSongCommand.Execute(null);
        }
    }

    private Task CopyTextAsync(string text)
    {
        if (CopyTextOverride is { } copy)
        {
            return copy(text);
        }

        return TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard ? clipboard.SetTextAsync(text) : Task.CompletedTask;
    }

    // ------------------------------------------------------------------ arrangement: menus

    private void FillArrangementMenu()
    {
        var items = new List<object>();
        if (Arrangement is { } a)
        {
            foreach (string name in a.Names)
            {
                MenuItem choice = TextItem(name);
                choice.Command = a.SelectArrangementCommand;
                choice.CommandParameter = name;
                choice.ToggleType = MenuItemToggleType.Radio;
                choice.IsChecked = name == a.SelectedArrangement;
                items.Add(choice);
            }

            items.Add(new Separator());
            MenuItem saveAs = TextItem(Loc.Get("Slides.Arrangement.SaveAs"));
            saveAs.IsEnabled = a.SaveCommand.CanExecute(null);
            saveAs.Click += (_, _) => Dispatcher.UIThread.Post(() => _saveFlyout.ShowAt(SaveButton));
            items.Add(saveAs);
            if (a.IsModified)
            {
                MenuItem revert = TextItem(Loc.Get("Slides.Arrangement.Revert"));
                revert.Command = a.RevertCommand;
                items.Add(revert);
            }
        }

        _arrangementMenu.ItemsSource = items;
    }

    private void FillAddMenu()
    {
        var items = new List<object>();
        if (Arrangement is { } a)
        {
            string? overrides = _vm?.Prefs.SectionColorOverrides;
            foreach (ArrangementChipViewModel section in a.AvailableSections)
            {
                var swatch = new Border { Background = SectionBrushes.Fill(section.ColorKind, overrides) };
                swatch.Classes.Add("swatch");
                MenuItem add = TextItem(section.Name == section.Label ? section.Name : section.Name + "  (" + section.Label + ")");
                add.Icon = swatch;
                add.Command = a.AddSectionCommand;
                add.CommandParameter = section.Label;
                items.Add(add);
            }
        }

        _addMenu.ItemsSource = items;
    }

    private void OnSaveNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SaveAndClose();
            e.Handled = true;
        }
    }

    private void SaveAndClose()
    {
        if (Arrangement is { } a && a.SaveCommand.CanExecute(null))
        {
            a.SaveCommand.Execute(null);
        }

        _saveFlyout.Hide();
    }

    // ------------------------------------------------------------------ arrangement: chips

    /// <summary>The place in the sequence where something dropped at <paramref name="x"/> lands (0 = before the first chip).</summary>
    private int InsertionIndex(double x)
    {
        int count = SequenceList.ItemCount;
        for (int i = 0; i < count; i++)
        {
            if (ChipBounds(i) is { } b && x < b.X + (b.Width / 2))
            {
                return i;
            }
        }

        return count;
    }

    private int ChipAt(Point p)
    {
        for (int i = 0; i < SequenceList.ItemCount; i++)
        {
            if (ChipBounds(i) is { } b && p.X >= b.X && p.X < b.Right)
            {
                return i;
            }
        }

        return -1;
    }

    private Rect? ChipBounds(int index) =>
        SequenceList.ContainerFromIndex(index) is { } c && c.TranslatePoint(default, SequenceList) is { } origin
            ? new Rect(origin, c.Bounds.Size)
            : null;

    private void OnChipPressed(object? sender, PointerPressedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(SequenceList);
        int index = ChipAt(point.Position);
        if (point.Properties.IsRightButtonPressed)
        {
            // The menu is about the chip under the pointer.
            if (index >= 0 && Arrangement is { } a)
            {
                a.SelectedIndex = index;
            }

            return;
        }

        _dragFrom = point.Properties.IsLeftButtonPressed ? index : -1;
        _dragStart = point.Position;
        _dragging = false;
    }

    private void OnChipMoved(object? sender, PointerEventArgs e)
    {
        if (_dragFrom < 0)
        {
            return;
        }

        Point p = e.GetPosition(SequenceList);
        if (!_dragging && Math.Abs(p.X - _dragStart.X) < DragThreshold)
        {
            return;
        }

        _dragging = true;
        int target = InsertionIndex(p.X);
        double x = target < SequenceList.ItemCount
            ? ChipBounds(target)?.X - 3 ?? 0
            : ChipBounds(SequenceList.ItemCount - 1)?.Right - 1 ?? 0;
        Canvas.SetLeft(DropMark, Math.Clamp(x, 0, Math.Max(0, SequenceList.Bounds.Width - 2)));
        DropMark.Height = SequenceList.Bounds.Height;
        DropMark.IsVisible = true;
    }

    private void OnChipReleased(object? sender, PointerReleasedEventArgs e)
    {
        // A drop counts when the left button lets go on or near the bar; anywhere else the drag is given up.
        Point p = e.GetPosition(SequenceList);
        bool near = p.Y >= -24 && p.Y <= SequenceList.Bounds.Height + 24;
        if (_dragging && _dragFrom >= 0 && near && e.InitialPressMouseButton == MouseButton.Left && Arrangement is { } a)
        {
            int target = InsertionIndex(p.X);
            a.Move(_dragFrom, target > _dragFrom ? target - 1 : target);
        }

        EndDrag();
    }

    private void EndDrag()
    {
        _dragFrom = -1;
        _dragging = false;
        DropMark.IsVisible = false;
    }

    /// <summary>The wheel moves a row of chips that is longer than the bar.</summary>
    private void OnChipWheel(object? sender, PointerWheelEventArgs e)
    {
        if (SequenceList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll && scroll.Extent.Width > scroll.Viewport.Width)
        {
            double delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
            scroll.Offset = new Vector(Math.Clamp(scroll.Offset.X - (delta * 48), 0, scroll.Extent.Width - scroll.Viewport.Width), 0);
            e.Handled = true;
        }
    }

    /// <summary>
    /// The plain arrow keys page the slides, also while the chips have the focus. With the keyboard the chips use
    /// Ctrl+Left / Ctrl+Right to choose, Alt+Left / Alt+Right to move and Delete to remove.
    /// </summary>
    private void OnChipKeyDown(object? sender, KeyEventArgs e)
    {
        if (Arrangement is not { Sequence.Count: > 0 } a)
        {
            return;
        }

        bool left = e.Key == Key.Left, right = e.Key == Key.Right;
        if ((left || right) && e.KeyModifiers == KeyModifiers.Control)
        {
            a.SelectedIndex = Math.Clamp(a.SelectedIndex + (right ? 1 : -1), 0, a.Sequence.Count - 1);
            e.Handled = true;
        }
        else if ((left || right) && e.KeyModifiers == KeyModifiers.Alt)
        {
            (right ? a.MoveRightCommand : a.MoveLeftCommand).Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None)
        {
            a.RemoveEntryCommand.Execute(null);
            e.Handled = true;
        }

        if (e.Handled)
        {
            // A chip that moved is a new control, and the old one took the focus with it: the next key must land on the chips again.
            SequenceList.UpdateLayout();
            (SequenceList.ContainerFromIndex(a.SelectedIndex) ?? SequenceList.ContainerFromIndex(0))?.Focus(NavigationMethod.Directional);
        }
    }

    private void OnChipsGotFocus(object? sender, RoutedEventArgs e)
    {
        // Reached with Tab: there must be a chip to act on.
        if (Arrangement is { SelectedIndex: < 0, Sequence.Count: > 0 } a)
        {
            a.SelectedIndex = 0;
        }
    }
}
