// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views;

/// <summary>
/// The operator's main window. It keeps the layout of the areas (each area is a view of its own), the window-level key handler,
/// which is the only place where keys become commands (see <see cref="KeyMap"/>), and the preview timer.
/// </summary>
public sealed partial class MainWindow : Window
{
    private const double NarrowWidth = 1180;
    private const int SourceColumn = 0;
    private const int LiveColumnIndex = 4;

    /// <summary>The least room the slides keep, whatever the widths of the side panels.</summary>
    private const double CentreMinWidth = 320;

    // Keys of one-shot shortcuts that are held down: a key that repeats must not make a row of services or windows.
    private readonly HashSet<Key> _held = [];
    private DispatcherTimer? _timer;
    private MainViewModel? _vm;

    /// <summary>Creates the window.</summary>
    public MainWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
        SizeChanged += (_, e) =>
        {
            UpdateNarrow(e.NewSize.Width);
            ApplyPanelLayout();
        };
        AddHandler(KeyUpEvent, (_, e) => _held.Remove(e.Key), RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) => _held.Clear();
        SourceSplitter.DragCompleted += (_, _) => StorePanelWidths();
        LiveSplitter.DragCompleted += (_, _) => StorePanelWidths();
        Opened += (_, _) => StartTimer();
        Closed += (_, _) => StopTimer();
        Closing += (_, _) => StopTimer();
        DataContextChanged += (_, _) => Attach();
    }

    private void Attach()
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmChanged;
            _vm.Prefs.PropertyChanged -= OnPrefsChanged;
            _vm.ExitRequested -= Close;
        }

        _vm = DataContext as MainViewModel;
        if (_vm is null)
        {
            return;
        }

        _vm.PropertyChanged += OnVmChanged;
        _vm.Prefs.PropertyChanged += OnPrefsChanged;
        _vm.ExitRequested += Close;
        UpdateNarrow(Bounds.Width > 0 ? Bounds.Width : Width);
        ApplyPanelLayout();
    }

    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.ShowSourcePanel) or nameof(MainViewModel.ShowLiveColumn))
        {
            ApplyPanelLayout();
        }
    }

    private void OnPrefsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(UiPreferences.SourcePanelWidth) or nameof(UiPreferences.LiveColumnWidth))
        {
            ApplyPanelLayout();
        }
    }

    /// <summary>
    /// Sizes the two side panels from the preferences; a hidden panel gives its column back to the slides. The slides always keep
    /// <see cref="CentreMinWidth"/>: widths that were stored on a large screen are brought back to what this window has room for,
    /// without changing the preference.
    /// </summary>
    private void ApplyPanelLayout()
    {
        if (_vm is null)
        {
            return;
        }

        double total = Bounds.Width > 0 ? Bounds.Width : Width;
        bool source = _vm.ShowSourcePanel;
        bool live = _vm.ShowLiveColumn;
        double budget = Math.Max(0, total - CentreMinWidth - 2);
        double min = UiPreferences.MinPanelWidth;
        double sourceMax = Math.Clamp(budget - (live ? min : 0), min, UiPreferences.MaxPanelWidth);
        double sourceWidth = source ? Math.Clamp(_vm.Prefs.SourcePanelWidth, min, sourceMax) : 0;
        double liveMax = Math.Clamp(budget - sourceWidth, min, UiPreferences.MaxPanelWidth);
        double liveWidth = live ? Math.Clamp(_vm.Prefs.LiveColumnWidth, min, liveMax) : 0;
        SetColumn(SourceColumn, source, sourceWidth, Math.Clamp(budget - liveWidth, min, UiPreferences.MaxPanelWidth));
        SetColumn(LiveColumnIndex, live, liveWidth, liveMax);
    }

    private void SetColumn(int index, bool visible, double width, double max)
    {
        ColumnDefinition column = MainArea.ColumnDefinitions[index];
        // Order matters: the minimum may never be above the maximum, also not for a moment.
        column.MinWidth = 0;
        column.MaxWidth = visible ? max : 0;
        column.MinWidth = visible ? UiPreferences.MinPanelWidth : 0;
        column.Width = new GridLength(width);
    }

    /// <summary>After a drag of a splitter: the new widths go to the preferences.</summary>
    private void StorePanelWidths()
    {
        if (_vm is null)
        {
            return;
        }

        if (_vm.ShowSourcePanel)
        {
            _vm.Prefs.SourcePanelWidth = (int)Math.Round(MainArea.ColumnDefinitions[SourceColumn].ActualWidth);
        }

        if (_vm.ShowLiveColumn)
        {
            _vm.Prefs.LiveColumnWidth = (int)Math.Round(MainArea.ColumnDefinitions[LiveColumnIndex].ActualWidth);
        }

        // Also when the stored number did not change: the limits of the other panel follow the new widths.
        ApplyPanelLayout();
    }

    private void UpdateNarrow(double width)
    {
        if (_vm is not null)
        {
            _vm.IsNarrow = width < NarrowWidth;
        }
    }

    /// <summary>Stops the 10 Hz preview timer (window closing, application exit) before the host disposes the preview rings.</summary>
    public void StopTimer()
    {
        _timer?.Stop();
        _vm?.Live.Stop();
    }

    private void StartTimer()
    {
        // 10 Hz: pulls preview frames into the Live panel and updates the clock. No I/O on this tick (G-5).
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => _vm?.Live.Tick());
        _timer.Start();
    }

    private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (_vm is null || e.Handled)
        {
            return;
        }

        object? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        // While the focus is inside the Edit workspace (its lists and tabs too) the keys belong to the editor: nothing pages. F1-F4 still work.
        // The logical tree is asked, so that an open drop-down of the editor (a popup of its own) counts too.
        // Without any focus (the button that had it was disabled or hidden, its list row was replaced) they are the editor's too.
        bool editing = focused is Avalonia.LogicalTree.ILogical inEdit
            ? Avalonia.LogicalTree.LogicalExtensions.GetLogicalAncestors(inEdit).Contains(EditWorkspace)
            : _vm.IsEditWorkspace;
        FocusKind kind = editing || (ReferenceEquals(focused, this) && _vm.IsEditWorkspace)
            ? FocusKind.TextInput
            : KeyMap.Classify(focused);

        if (e.Key == Key.Escape && _vm.Prompt is not null)
        {
            _vm.Prompt = null;
            e.Handled = true;
            return;
        }

        KeyAction action = KeyMap.Map(e.Key, e.KeyModifiers, kind, _vm.PreviewMode);
        if (action.Command != KeyCommand.None)
        {
            // Paging and the output keys repeat while held, as before; the shortcuts that create or open something act once per press.
            if (!KeyMap.IsMainWindowOnly(action.Command) || _held.Add(e.Key))
            {
                _vm.Handle(action);
            }

            e.Handled = true;
        }
    }
}
