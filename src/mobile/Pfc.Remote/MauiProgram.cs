// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Contracts;
using Pfc.Remote.Core;
using Pfc.Remote.Pages;
using ZXing.Net.Maui.Controls;

namespace Pfc.Remote;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        MauiAppBuilder builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>().UseBarcodeReader();

        IServiceCollection s = builder.Services;

        // Platform services behind the abstractions of Pfc.Remote.Core.
        s.AddSingleton<ISecureStore, MauiSecureStore>();
        s.AddSingleton<ISettingsStore, MauiSettingsStore>();
        s.AddSingleton<IUiDispatcher, MauiDispatcher>();
        s.AddSingleton<IHaptics, MauiHaptics>();
        s.AddSingleton<IKeepAwake, MauiKeepAwake>();
        s.AddSingleton<IServiceDiscovery>(_ => CreateDiscovery());
        s.AddSingleton(_ => new DeviceIdentity(
            string.IsNullOrWhiteSpace(DeviceInfo.Current.Name) ? DeviceInfo.Current.Model : DeviceInfo.Current.Name,
            DeviceInfo.Current.Platform == DevicePlatform.iOS ? Platforms.Ios : DeviceInfo.Current.Platform == DevicePlatform.Android ? Platforms.Android : Platforms.Other));

        // Logic of Pfc.Remote.Core.
        s.AddSingleton(sp => new RemoteSession(sp.GetRequiredService<ISecureStore>(), sp.GetRequiredService<DeviceIdentity>()));
        s.AddSingleton(sp => new PairingClient(sp.GetRequiredService<DeviceIdentity>()));
        s.AddSingleton<ControlViewModel>();
        s.AddSingleton<ServiceViewModel>();
        s.AddSingleton<SlidesViewModel>();
        s.AddSingleton<SettingsViewModel>();
        s.AddSingleton(sp => new PairingViewModel(
            sp.GetRequiredService<RemoteSession>(), sp.GetRequiredService<PairingClient>(), sp.GetRequiredService<IServiceDiscovery>(),
            sp.GetRequiredService<IUiDispatcher>(), canScanQr: true));
        s.AddSingleton<KeyRouter>();
        s.AddSingleton<KeepAwakeCoordinator>();

        s.AddTransient<StartupPage>();
        s.AddTransient<PairingPage>();
        s.AddTransient<ControlPage>();
        s.AddTransient<ServicePage>();
        s.AddTransient<SlidesPage>();
        s.AddTransient<SettingsPage>();
        s.AddTransient<ScanPage>();

        return builder.Build();
    }

    private static IServiceDiscovery CreateDiscovery()
    {
#if ANDROID
        return new AndroidServiceDiscovery();
#elif IOS
        return new IosServiceDiscovery();
#else
        return new NullServiceDiscovery();
#endif
    }
}
