// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Desktop.Views;

namespace Pfc.Desktop;

/// <summary>The application. The integration step supplies the real <see cref="AppHostFactory"/>.</summary>
public sealed class App : Application
{
    /// <summary>Command-line options.</summary>
    public static DesktopOptions Options { get; set; } = new();

    /// <summary>Creates the host (engine, server, library). Replaced by the integrated app.</summary>
    public static AppHostFactory HostFactory { get; set; } = DesktopBootstrap.StandaloneFactory;

    /// <summary>The main view model once the app is running.</summary>
    public MainViewModel? Main { get; private set; }

    /// <inheritdoc />
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <inheritdoc />
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new StartupWindow();
            _ = StartAsync(desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task StartAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            IAppHost host = await Task.Run(() => HostFactory(Options, CancellationToken.None));
            var prefs = new UiPreferences(host.Library);
            await prefs.LoadAsync();
            Loc.SetLanguage(prefs.Language);

            var window = new MainWindow();
            var vm = new MainViewModel(host, prefs, new AvaloniaUiDispatcher(), new WindowScreenService(window), new StorageFilePicker(window));
            Main = vm;
            window.DataContext = vm;
            await vm.InitializeAsync();
            StartupWindow? splash = desktop.MainWindow as StartupWindow;
            desktop.MainWindow = window;
            window.Show();
            splash?.Close();
            window.Closing += (_, _) => vm.FlushAsync().GetAwaiter().GetResult();
            desktop.Exit += (_, _) =>
            {
                vm.Dispose();
                host.DisposeAsync().AsTask().GetAwaiter().GetResult();
            };
        }
        catch (Exception ex) when (ex is Pfc.Storage.StorageException or IOException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException)
        {
            if (desktop.MainWindow is StartupWindow splash)
            {
                splash.ShowError(ex.Message);
            }
        }
    }
}
