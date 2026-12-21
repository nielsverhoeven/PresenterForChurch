// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Remote.Core;

namespace Pfc.Remote;

public partial class App : Application
{
    private readonly RemoteSession _session;

    public App(RemoteSession session, KeepAwakeCoordinator keepAwake)
    {
        InitializeComponent();
        _ = keepAwake; // created so that it follows the connection for the whole app lifetime
        _session = session;
        UserAppTheme = AppTheme.Dark; // always dark: a lit phone must not glare in a dark auditorium
        _session.PairingChanged += OnPairingChanged;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(new AppShell());
        window.Resumed += (_, _) => _session.OnResume(); // back from the background: new connection, fresh snapshot
        window.Created += async (_, _) => await UiGuard.RunAsync(StartAsync);
        return window;
    }

    private async Task StartAsync()
    {
        bool paired;
        try
        {
            paired = await _session.RestoreAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"Restoring the pairing failed: {ex.GetType().Name}");
            paired = false;
        }

        await UiGuard.RunAsync(() => Navigate(paired));
    }

    private void OnPairingChanged() => MainThread.BeginInvokeOnMainThread(async () => await UiGuard.RunAsync(() => Navigate(_session.Server is not null)));

    private static async Task Navigate(bool paired)
    {
        if (MainThread.IsMainThread)
        {
            await Shell.Current.GoToAsync(paired ? Routes.Control : Routes.Pairing);
        }
        else
        {
            await MainThread.InvokeOnMainThreadAsync(() => Shell.Current.GoToAsync(paired ? Routes.Control : Routes.Pairing));
        }
    }
}
