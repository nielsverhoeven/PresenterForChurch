// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Remote.Core;

namespace Pfc.Remote.Pages;

public partial class PairingPage : ContentPage
{
    private readonly PairingViewModel _viewModel;

    public PairingPage(PairingViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = viewModel;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.StartDiscovery();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _viewModel.StopDiscovery();
    }

    // The camera permission is requested only now, when the user asks to scan.
    private async void OnScanClicked(object? sender, EventArgs e) => await UiGuard.RunAsync(ScanAsync);

    private async Task ScanAsync()
    {
        PermissionStatus status = await Permissions.CheckStatusAsync<Permissions.Camera>();
        if (status != PermissionStatus.Granted)
        {
            status = await Permissions.RequestAsync<Permissions.Camera>();
        }

        if (status != PermissionStatus.Granted)
        {
            await DisplayAlertAsync(AppResources.Get("Scan_Title"), AppResources.Get("Scan_PermissionDenied"), AppResources.Get("Common_Ok"));
            return;
        }

        await Shell.Current.GoToAsync(Routes.Scan);
    }
}
