// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Remote.Core;

namespace Pfc.Remote.Pages;

public partial class ControlPage : ContentPage
{
    private const double WideThreshold = 720;

    private readonly KeyRouter _keys;
    private readonly ServiceViewModel _service;
    private bool _wide;

    public ControlPage(ControlViewModel viewModel, ServiceViewModel service, KeyRouter keys)
    {
        InitializeComponent();
        BindingContext = viewModel;
        _service = service;
        _keys = keys;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _keys.IsActive = true; // volume keys and clicker keys only while this screen is in front
    }

    protected override void OnDisappearing()
    {
        _keys.IsActive = false;
        base.OnDisappearing();
    }

    // Tablet or landscape: show control and service side by side.
    private void OnSizeChanged(object? sender, EventArgs e)
    {
        bool wide = Width >= WideThreshold && Width > Height;
        if (wide == _wide)
        {
            return;
        }

        _wide = wide;
        ServicePane.IsVisible = wide;
        ServiceButton.IsVisible = !wide;
        SettingsButton.IsVisible = !wide;
        Root.ColumnDefinitions = wide
            ? [new ColumnDefinition(new GridLength(1.4, GridUnitType.Star)), new ColumnDefinition(new GridLength(1, GridUnitType.Star))]
            : [new ColumnDefinition(GridLength.Star)];
        if (wide && ServiceHost.Content is null)
        {
            ServiceHost.Content = new ServiceListView(_service, closeOnPick: false);
        }

    }

    // Tapping the status card opens the slide list of the live item.
    private async void OnStatusTapped(object? sender, TappedEventArgs e) => await UiGuard.RunAsync(() => Shell.Current.GoToAsync(Routes.Slides));

    private async void OnServiceClicked(object? sender, EventArgs e) => await UiGuard.RunAsync(() => Shell.Current.GoToAsync(Routes.Service));

    private async void OnSlidesClicked(object? sender, EventArgs e) => await UiGuard.RunAsync(() => Shell.Current.GoToAsync(Routes.Slides));

    private async void OnSettingsClicked(object? sender, EventArgs e) => await UiGuard.RunAsync(() => Shell.Current.GoToAsync(Routes.Settings));
}
