// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views.Live;

/// <summary>The Live column of the main window (work package UX4).</summary>
public sealed partial class LiveColumnView : UserControl
{
    /// <summary>Creates the view.</summary>
    public LiveColumnView()
    {
        InitializeComponent();
        Pictures.DoubleTapped += (_, e) =>
        {
            if (DataContext is MainViewModel vm)
            {
                vm.Live.ToggleAllCommand.Execute(null);
                e.Handled = true;
            }
        };
    }
}
