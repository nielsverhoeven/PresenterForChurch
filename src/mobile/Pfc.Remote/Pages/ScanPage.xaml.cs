// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Remote.Core;
using ZXing.Net.Maui;

namespace Pfc.Remote.Pages;

/// <summary>Camera view that reads one PfC pairing QR code and hands its text to the pairing view model.</summary>
public partial class ScanPage : ContentPage
{
    private readonly PairingViewModel _viewModel;
    private int _handled;

    public ScanPage(PairingViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        Reader.Options = new BarcodeReaderOptions { Formats = BarcodeFormat.QrCode, AutoRotate = true, Multiple = false };
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _handled = 0;
        Reader.IsDetecting = true;
    }

    protected override void OnDisappearing()
    {
        Reader.IsDetecting = false;
        base.OnDisappearing();
    }

    private void OnBarcodesDetected(object? sender, BarcodeDetectionEventArgs e)
    {
        string? text = e.Results?.FirstOrDefault()?.Value;
        if (string.IsNullOrEmpty(text) || Interlocked.Exchange(ref _handled, 1) != 0)
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(async () => await UiGuard.RunAsync(async () =>
        {
            Reader.IsDetecting = false;
            await Shell.Current.GoToAsync("..");
            await _viewModel.PairWithQrAsync(text);
        }));
    }

    private async void OnCancelClicked(object? sender, EventArgs e) => await UiGuard.RunAsync(() => Shell.Current.GoToAsync(".."));
}
