// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Remote.Core;

namespace Pfc.Remote.Pages;

public partial class SettingsPage : ContentPage
{
    private readonly SettingsViewModel _viewModel;

    public SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = viewModel;
        VersionLabel.Text = AppResources.Format("Settings_Version", AppInfo.Current.VersionString);
        // iOS does not allow an app to take over the volume buttons (App Store guideline 2.5.9): hide the option there.
        VolumeCard.IsVisible = DeviceInfo.Current.Platform == DevicePlatform.Android;
    }

    // After the pairing is gone the app navigates to the pairing screen by itself.
    private async void OnForgetClicked(object? sender, EventArgs e) => await UiGuard.RunAsync(ForgetAsync);

    private async Task ForgetAsync()
    {
        bool sure = await DisplayAlertAsync(AppResources.Get("Settings_Forget"), AppResources.Get("Settings_ForgetConfirm"),
            AppResources.Get("Common_Yes"), AppResources.Get("Common_No"));
        if (sure)
        {
            await _viewModel.ForgetCommand.ExecuteAsync(null);
        }
    }
}
