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
    private DispatcherTimer? _timer;
    private MainViewModel? _vm;

    /// <summary>Creates the window.</summary>
    public MainWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
        SizeChanged += (_, e) => UpdateNarrow(e.NewSize.Width);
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

    /// <summary>Sizes the two side panels from the preferences; a hidden panel gives its column back to the slides.</summary>
    private void ApplyPanelLayout()
    {
        if (_vm is null)
        {
            return;
        }

        SetColumn(SourceColumn, _vm.ShowSourcePanel, _vm.Prefs.SourcePanelWidth);
        SetColumn(LiveColumnIndex, _vm.ShowLiveColumn, _vm.Prefs.LiveColumnWidth);
    }

    private void SetColumn(int index, bool visible, int width)
    {
        ColumnDefinition column = MainArea.ColumnDefinitions[index];
        // Order matters: the minimum may never be above the maximum, also not for a moment.
        column.MinWidth = 0;
        column.MaxWidth = visible ? UiPreferences.MaxPanelWidth : 0;
        column.MinWidth = visible ? UiPreferences.MinPanelWidth : 0;
        column.Width = new GridLength(visible ? Math.Clamp(width, UiPreferences.MinPanelWidth, UiPreferences.MaxPanelWidth) : 0);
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
        FocusKind kind = KeyMap.Classify(focused);

        if (e.Key == Key.Escape && _vm.Prompt is not null)
        {
            _vm.Prompt = null;
            e.Handled = true;
            return;
        }

        KeyAction action = KeyMap.Map(e.Key, e.KeyModifiers, kind, _vm.PreviewMode);
        if (action.Command != KeyCommand.None)
        {
            _vm.Handle(action);
            e.Handled = true;
        }
    }
}
