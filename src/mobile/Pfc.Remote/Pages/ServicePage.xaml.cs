// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Remote.Core;

namespace Pfc.Remote.Pages;

public partial class ServicePage : ContentPage
{
    public ServicePage(ServiceViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
        Host.Content = new ServiceListView(viewModel, closeOnPick: true);
    }

    private async void OnSlidesClicked(object? sender, EventArgs e) => await UiGuard.RunAsync(() => Shell.Current.GoToAsync(Routes.Slides));
}
