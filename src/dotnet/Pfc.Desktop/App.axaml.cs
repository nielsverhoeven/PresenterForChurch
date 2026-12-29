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
    public static AppHostFactory HostFactory { get; set; } = DesktopBootstrap.DefaultFactory;

    private readonly List<IDisposable> _signals = [];

    private static void RequestExit(IClassicDesktopStyleApplicationLifetime desktop, System.Runtime.InteropServices.PosixSignalContext context)
    {
        context.Cancel = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => desktop.Shutdown());
    }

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
            // SIGTERM / SIGINT (service stop, Ctrl+C in a terminal) end the app the same way as closing the window,
            // so that the engine and the gateways are stopped too.
            _signals.Add(System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, c => RequestExit(desktop, c)));
            _signals.Add(System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGINT, c => RequestExit(desktop, c)));
            _ = StartAsync(desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// The monitors for the Outputs screen. Assumption: Avalonia's <c>Screens.All</c> and the engine's monitor list (winit)
    /// come in the same order, so the position in this list is the engine's <c>monitor_index</c>. The index is part of the name,
    /// so the operator can correct a wrong guess by hand.
    /// </summary>
    private static List<MonitorInfo> MonitorList(Avalonia.Controls.Window window)
    {
        if (window.Screens is not { } screens)
        {
            return [];
        }

        var list = new List<MonitorInfo>();
        for (int i = 0; i < screens.All.Count; i++)
        {
            Avalonia.Platform.Screen s = screens.All[i];
            string name = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"#{i}{(s.IsPrimary ? " (primary)" : string.Empty)}");
            list.Add(new MonitorInfo(i.ToString(System.Globalization.CultureInfo.InvariantCulture), name, s.Bounds.Width, s.Bounds.Height, s.IsPrimary, s.Bounds.X, s.Bounds.Y));
        }

        return list;
    }

    private async Task StartAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            IAppHost host = await Task.Run(() => HostFactory(Options, CancellationToken.None));
            var prefs = new UiPreferences(host.Library);
            await prefs.LoadAsync();
            Loc.SetLanguage(prefs.EffectiveLanguage);

            var window = new MainWindow();
            if (host is IntegratedAppHost integrated)
            {
                integrated.MonitorProvider = () => MonitorList(window);
            }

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
                window.StopTimer();
                vm.Dispose();
                // Off the UI thread, so that nothing in the shutdown can wait for it; bounded so that a stuck part cannot keep the app alive.
                Task.Run(() => host.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(15));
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
