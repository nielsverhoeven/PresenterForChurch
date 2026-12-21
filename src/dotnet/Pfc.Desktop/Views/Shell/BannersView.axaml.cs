// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Threading;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views.Shell;

/// <summary>The banners of the main window: error, pairing and the quick input (work package UX4).</summary>
public sealed partial class BannersView : UserControl
{
    private MainViewModel? _vm;

    /// <summary>Creates the view.</summary>
    public BannersView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach();
    }

    private void Attach()
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmChanged;
        }

        _vm = DataContext as MainViewModel;
        if (_vm is not null)
        {
            _vm.PropertyChanged += OnVmChanged;
        }
    }

    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // A prompt that opens gets the cursor, so that the operator can type at once.
        if (e.PropertyName == nameof(MainViewModel.Prompt) && _vm?.Prompt is not null)
        {
            Dispatcher.UIThread.Post(() => PromptText?.Focus(), DispatcherPriority.Input);
        }
    }
}
