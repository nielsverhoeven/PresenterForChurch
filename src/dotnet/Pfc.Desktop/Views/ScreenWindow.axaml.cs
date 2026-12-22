// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views;

/// <summary>A non-modal window that hosts one secondary screen. Esc closes it.</summary>
public sealed partial class ScreenWindow : Window
{
    private DispatcherTimer? _timer;
    private readonly MainViewModel? _main;

    /// <summary>Creates the window for a screen view model. <paramref name="main"/> receives the live shortcuts that are pressed in this window.</summary>
    public ScreenWindow(object viewModel, string title, MainViewModel? main = null)
    {
        _main = main;
        InitializeComponent();
        Title = title;
        if (viewModel is SettingsViewModel)
        {
            Height = 860;
        }

        if (viewModel is SongSelectViewModel)
        {
            Width = 1360;
            Height = 860;
        }

        if (viewModel is IScreenSize size)
        {
            MinWidth = Math.Min(MinWidth, size.ScreenWidth);
            MinHeight = Math.Min(MinHeight, size.ScreenHeight);
            Width = size.ScreenWidth;
            Height = size.ScreenHeight;
        }

        ScreenViewModel = viewModel;
        Host.Content = viewModel;
        DataContext = viewModel;
        if (viewModel is IScreenViewModel screen)
        {
            screen.CloseRequested += Close;
        }

        if (viewModel is RemoteViewModel remote)
        {
            _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => remote.Tick());
            _timer.Start();
        }

        // The live shortcuts (F1-F4, page keys, ...) keep working while this window has focus: the operator has the song editor or
        // the themes open during a service and still has to be able to blank the screen. Same key map and same text-focus rule as the main window.
        AddHandler(KeyDownEvent, OnKeyDownTunnel, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !e.Handled)
            {
                Close();
                e.Handled = true;
            }
        };
    }

    private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (_main is null || e.Handled)
        {
            return;
        }

        FocusKind kind = KeyMap.Classify(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement());
        KeyAction action = KeyMap.Map(e.Key, e.KeyModifiers, kind, _main.PreviewMode);
        if (action.Command == KeyCommand.None || KeyMap.IsMainWindowOnly(action.Command))
        {
            return;
        }

        if (action.Command is KeyCommand.FocusSearch or KeyCommand.LowerThirdInput or KeyCommand.StageMessageInput)
        {
            // These act on the main window's own controls: bring it forward first.
            (Owner as Window)?.Activate();
        }

        _main.Handle(action);
        e.Handled = true;
    }

    /// <summary>Required by the XAML loader.</summary>
    public ScreenWindow()
        : this(new object(), string.Empty)
    {
    }

    /// <summary>The view model shown.</summary>
    public object ScreenViewModel { get; }

    /// <inheritdoc />
    protected override void OnClosed(EventArgs e)
    {
        _timer?.Stop();
        if (ScreenViewModel is IDisposable d)
        {
            d.Dispose();
        }

        base.OnClosed(e);
    }
}

/// <summary>Opens screens as non-modal windows owned by the main window; one window per kind except song editors.</summary>
public sealed class WindowScreenService : IScreenService
{
    private readonly Window _owner;
    private readonly Dictionary<Type, ScreenWindow> _open = [];

    /// <summary>Creates the service.</summary>
    public WindowScreenService(Window owner) => _owner = owner;

    /// <summary>The windows that are open (tests, screenshots).</summary>
    public IReadOnlyCollection<ScreenWindow> OpenWindows => _open.Values;

    /// <summary>The window of the last <see cref="Show"/> call.</summary>
    public ScreenWindow? Last { get; private set; }

    /// <inheritdoc />
    public void Show(object viewModel, string title)
    {
        Type key = viewModel.GetType();
        if (viewModel is not SongEditorViewModel && _open.TryGetValue(key, out ScreenWindow? existing))
        {
            existing.Activate();
            Last = existing;
            return;
        }

        var window = new ScreenWindow(viewModel, title, _owner.DataContext as MainViewModel);
        if (viewModel is not SongEditorViewModel)
        {
            _open[key] = window;
            window.Closed += (_, _) => _open.Remove(key);
        }

        Last = window;
        window.Show(_owner);
    }
}
