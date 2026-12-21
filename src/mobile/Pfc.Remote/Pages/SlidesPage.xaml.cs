// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Remote.Core;

namespace Pfc.Remote.Pages;

public partial class SlidesPage : ContentPage
{
    private readonly SlidesViewModel _viewModel;

    public SlidesPage(SlidesViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = viewModel;
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not CollectionView list || e.CurrentSelection.FirstOrDefault() is not SlideRow row)
        {
            return;
        }

        list.SelectedItem = null; // the same slide can be tapped again
        _viewModel.GotoCommand.Execute(row);
    }
}
