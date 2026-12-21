// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views;

/// <summary>
/// The "Import from SongSelect" screen. The browser is the platform's own web view (WebView2 on Windows); the screen only
/// shows the site and its address. It runs no script in the pages and does not read them: the song comes from the file the
/// user downloads there.
/// </summary>
public sealed partial class SongSelectView : UserControl
{
    private NativeWebView? _browser;

    /// <summary>Creates the view.</summary>
    public SongSelectView()
    {
        InitializeComponent();
        BackButton.Click += (_, _) => _browser?.GoBack();
        ForwardButton.Click += (_, _) => _browser?.GoForward();
        ReloadButton.Click += (_, _) => _browser?.Refresh();
        HomeButton.Click += (_, _) => _browser?.Navigate(SongSelectViewModel.StartPage);
    }

    /// <summary>
    /// False keeps the screen from creating a web view (tests, and computers where it misbehaves: start the app with
    /// <c>PFC_NO_EMBEDDED_BROWSER=1</c>). The screen then offers the user's own browser.
    /// </summary>
    public static bool EmbeddedBrowserEnabled { get; set; } =
        (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PFC_NO_EMBEDDED_BROWSER"));

    /// <summary>Folder of the browser profile (cookies of the SongSelect sign-in), separate from the user's own browser.</summary>
    public static string ProfileFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PresenterForChurch", "songselect-browser");

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is not SongSelectViewModel vm)
        {
            return;
        }

        vm.ReadClipboard = ReadClipboardAsync;
        if (_browser is not null)
        {
            return;
        }

        if (!EmbeddedBrowserEnabled || !RuntimePresent())
        {
            vm.BrowserAvailable = false;
            return;
        }

        try
        {
            var browser = new NativeWebView();
            if (OperatingSystem.IsWindows())
            {
                // Only the current engine; never the legacy one.
                browser.AdapterPreference = [WebViewAdapterType.WebView2];
            }

            browser.AdapterCreated += (_, _) => CheckAdapter(browser);
            browser.EnvironmentRequested += OnEnvironmentRequested;
            browser.NavigationStarted += (_, args) => ShowAddress(args.Request);
            browser.NavigationCompleted += (_, args) => ShowAddress(args.Request);
            browser.NewWindowRequested += (_, args) =>
            {
                // Links that ask for a new window (sign-in, help) open in this same view.
                args.Handled = true;
                if (args.Request is { } target && target.Scheme == Uri.UriSchemeHttps)
                {
                    browser.Navigate(target);
                }
            };
            BrowserHost.Content = browser;
            _browser = browser;
            browser.Navigate(SongSelectViewModel.StartPage);
            vm.Address = SongSelectViewModel.StartPage.AbsoluteUri;
            vm.BrowserAvailable = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // No web view runtime on this computer: fall back to the user's own browser.
            AppLog.Write("SongSelect: no embedded browser: " + ex.Message);
            BrowserHost.Content = null;
            _browser = null;
            vm.BrowserAvailable = false;
        }
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        BrowserHost.Content = null;
        _browser = null;
    }

    /// <summary>On Windows the web view needs the WebView2 runtime (part of Windows 11, installed with Edge on Windows 10).</summary>
    private static bool RuntimePresent()
    {
        if (!OperatingSystem.IsWindows())
        {
            return true;
        }

        const string client = @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        const string client32 = @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        try
        {
            return HasVersion(Microsoft.Win32.Registry.LocalMachine, client32)
                || HasVersion(Microsoft.Win32.Registry.LocalMachine, client)
                || HasVersion(Microsoft.Win32.Registry.CurrentUser, client);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // Cannot tell: let the control try.
            return true;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool HasVersion(Microsoft.Win32.RegistryKey root, string path)
    {
        using Microsoft.Win32.RegistryKey? key = root.OpenSubKey(path);
        return key?.GetValue("pv") is string version && version.Length > 0 && version != "0.0.0.0";
    }

    // The control creates its engine after it is attached and reports a missing one here instead of throwing.
    private void CheckAdapter(NativeWebView browser)
    {
        if (browser.AdapterInfo is DetailedWebViewAdapterInfo { IsInstalled: false } or DetailedWebViewAdapterInfo { IsSupported: false }
            && ReferenceEquals(_browser, browser) && DataContext is SongSelectViewModel vm)
        {
            AppLog.Write("SongSelect: the embedded browser is not available on this computer.");
            BrowserHost.Content = null;
            _browser = null;
            vm.BrowserAvailable = false;
        }
    }

    private static void OnEnvironmentRequested(object? sender, WebViewEnvironmentRequestedEventArgs e)
    {
        if (e is WindowsWebView2EnvironmentRequestedEventArgs webView2)
        {
            string folder = ProfileFolder();
            Directory.CreateDirectory(folder);
            webView2.UserDataFolder = folder;
        }
    }

    private void ShowAddress(Uri? address)
    {
        if (DataContext is SongSelectViewModel vm && address is not null)
        {
            vm.Address = address.AbsoluteUri;
        }

        BackButton.IsEnabled = _browser?.CanGoBack ?? false;
        ForwardButton.IsEnabled = _browser?.CanGoForward ?? false;
    }

    private async Task<string?> ReadClipboardAsync()
    {
        IClipboard? clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        return clipboard is null ? null : await clipboard.TryGetTextAsync();
    }
}
