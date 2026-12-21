// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Remote.Pages;

namespace Pfc.Remote;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();
        Routing.RegisterRoute(Routes.Service, typeof(ServicePage));
        Routing.RegisterRoute(Routes.Slides, typeof(SlidesPage));
        Routing.RegisterRoute(Routes.Settings, typeof(SettingsPage));
        Routing.RegisterRoute(Routes.Scan, typeof(ScanPage));
    }
}

/// <summary>Navigation targets.</summary>
internal static class Routes
{
    public const string Pairing = "//pairing";
    public const string Control = "//control";
    public const string Service = "service";
    public const string Slides = "slides";
    public const string Settings = "settings";
    public const string Scan = "scan";
}
