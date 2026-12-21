// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views;

/// <summary>
/// The settings window's content. While it is on screen it tells the view model so (an import that ends meanwhile needs no
/// notice in the main window) and it lets the countdown of a pairing code run.
/// </summary>
public sealed partial class SettingsView : UserControl
{
    private DispatcherTimer? _timer;
    private SettingsViewModel? _shown;

    /// <summary>Creates the view.</summary>
    public SettingsView() => InitializeComponent();

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _shown = DataContext as SettingsViewModel;
        if (_shown is not null)
        {
            _shown.IsOpen = true;
        }

        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => (DataContext as SettingsViewModel)?.Tick());
        _timer.Start();
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_timer is not null && DataContext is SettingsViewModel vm && !ReferenceEquals(vm, _shown))
        {
            _shown?.IsOpen = false;
            _shown = vm;
            vm.IsOpen = true;
        }
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer?.Stop();
        _timer = null;
        if (_shown is not null)
        {
            _shown.IsOpen = false;
            _shown = null;
        }

        base.OnDetachedFromVisualTree(e);
    }
}
