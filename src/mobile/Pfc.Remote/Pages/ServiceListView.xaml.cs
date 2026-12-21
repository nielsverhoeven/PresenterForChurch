// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Remote.Core;

namespace Pfc.Remote.Pages;

public partial class ServiceListView : ContentView
{
    private readonly ServiceViewModel _viewModel;
    private readonly bool _closeOnPick;

    public ServiceListView(ServiceViewModel viewModel, bool closeOnPick)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _closeOnPick = closeOnPick;
        BindingContext = viewModel;
    }

    private async void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not CollectionView list || e.CurrentSelection.FirstOrDefault() is not ServiceItemRow row)
        {
            return;
        }

        await UiGuard.RunAsync(async () =>
        {
            list.SelectedItem = null; // so that the same item can be tapped again
            _viewModel.GotoCommand.Execute(row);
            if (_closeOnPick)
            {
                await Shell.Current.GoToAsync("..");
            }
        });
    }
}
