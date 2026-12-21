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

    /// <summary>Creates the window for a screen view model.</summary>
    public ScreenWindow(object viewModel, string title)
    {
        InitializeComponent();
        Title = title;
        if (viewModel is SettingsViewModel)
        {
            Height = 860;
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

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !e.Handled)
            {
                Close();
                e.Handled = true;
            }
        };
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

        var window = new ScreenWindow(viewModel, title);
        if (viewModel is not SongEditorViewModel)
        {
            _open[key] = window;
            window.Closed += (_, _) => _open.Remove(key);
        }

        Last = window;
        window.Show(_owner);
    }
}
