// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Storage;

namespace Pfc.Desktop.Views;

/// <summary>The operator's main window. The window-level key handler is the only place where keys become commands (see <see cref="KeyMap"/>).</summary>
public sealed partial class MainWindow : Window
{
    private const double NarrowWidth = 1180;
    private DispatcherTimer? _timer;
    private MainViewModel? _vm;

    /// <summary>Creates the window.</summary>
    public MainWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
        SizeChanged += (_, e) => UpdateNarrow(e.NewSize.Width);
        ServiceList.KeyDown += OnServiceListKeyDown;
        SongList.DoubleTapped += (_, _) => AddSelectedSong();
        SongList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                AddSelectedSong();
                e.Handled = true;
            }
        };
        SearchBox.KeyDown += OnSearchKeyDown;
        SizeS.Click += (_, _) => SetGridSize("S");
        SizeM.Click += (_, _) => SetGridSize("M");
        SizeL.Click += (_, _) => SetGridSize("L");
        Opened += (_, _) => StartTimer();
        Closed += (_, _) => StopTimer();
        Closing += (_, _) => StopTimer();
        DataContextChanged += (_, _) => Attach();
    }

    private void Attach()
    {
        if (_vm is not null)
        {
            _vm.Library.SearchFocusRequested -= FocusSearch;
            _vm.Prefs.PropertyChanged -= OnPrefsChanged;
            _vm.PropertyChanged -= OnVmChanged;
        }

        _vm = DataContext as MainViewModel;
        if (_vm is null)
        {
            return;
        }

        _vm.Library.SearchFocusRequested += FocusSearch;
        _vm.Prefs.PropertyChanged += OnPrefsChanged;
        _vm.PropertyChanged += OnVmChanged;
        UpdateSizeButtons();
        UpdateNarrow(Bounds.Width > 0 ? Bounds.Width : Width);
    }

    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Prompt) && _vm?.Prompt is not null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                PromptText?.Focus();
            }, DispatcherPriority.Input);
        }
    }

    private void OnPrefsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UiPreferences.GridSize))
        {
            UpdateSizeButtons();
        }
    }

    private void UpdateSizeButtons()
    {
        string size = _vm?.Prefs.GridSize ?? "M";
        SizeS.IsChecked = size == "S";
        SizeM.IsChecked = size == "M";
        SizeL.IsChecked = size == "L";
    }

    private void SetGridSize(string size)
    {
        if (_vm is not null)
        {
            _vm.Prefs.GridSize = size;
        }

        UpdateSizeButtons();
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

    private void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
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

    private void OnServiceListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None)
        {
            _vm.ServicePanel.RemoveSelectedCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Up)
        {
            _vm.ServicePanel.MoveUpCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Down)
        {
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

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        LibraryViewModel lib = _vm.Library;
        if (e.Key is Key.Down or Key.Up && lib.Songs.Count > 0)
        {
            int i = lib.SelectedSong is { } s ? lib.Songs.IndexOf(s) : -1;
            lib.SelectedSong = lib.Songs[Math.Clamp(i + (e.Key == Key.Down ? 1 : -1), 0, lib.Songs.Count - 1)];
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            AddSelectedSong();
            e.Handled = true;
        }
    }

    private void AddSelectedSong() => _vm?.Library.AddSongCommand.Execute(null);

    internal void OnServicePicked(object? sender, SelectionChangedEventArgs e)
    {
        if (_vm is not null && e.AddedItems.Count > 0 && e.AddedItems[0] is ServiceSummary summary)
        {
            _ = _vm.ServicePanel.OpenAsync(summary.Id);
            ServiceButton.Flyout?.Hide();
        }
    }
}
