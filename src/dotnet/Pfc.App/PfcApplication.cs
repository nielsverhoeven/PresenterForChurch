// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Net.NetworkInformation;
using Pfc.Domain;
using Pfc.Engine.Client;
using Pfc.Server;
using Pfc.Show;
using Pfc.Storage;
using Pfc.Sync;

namespace Pfc.App;

/// <summary>A monitor as the engine reports it (physical pixels in the virtual desktop).</summary>
public sealed record EngineMonitor(int Index, string Name, int X, int Y, int Width, int Height, double Scale, bool Primary);

/// <summary>
/// The composition root: library, show controller, themes in memory, the engine with its NDI gateways and preview rings, and
/// the remote-control server. Every part degrades on its own (no engine binary, no NDI runtime, port in use, no network)
/// and says so through <see cref="Status"/>; the rest keeps working.
/// </summary>
public sealed class PfcApplication : IAsyncDisposable
{
    private readonly PfcApplicationOptions _options;
    private readonly bool _ownsLibrary;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _statusGate = new();
    private readonly string _serverDataDirectory;
    private PresentationOutputs? _outputs;
    private ShowEngineBridge? _bridge;
    private RemoteServer? _server;
    private PreviewHub _preview = new(null);
    private AppOutputSettings _settings;
    private string? _engineProblem;
    private string? _remoteProblem;
    private IPAddress? _configuredBind;
    private int _configuredPort;
    private bool _bindIsAuto;
    private AppStatus _status;
    private string _statusSignature = string.Empty;
    private NdiGatewayHost? _hookedGateways;
    private System.Threading.Timer? _networkDebounce;
    private int _disposed;

    private PfcApplication(PfcApplicationOptions options, LibraryDatabase library, bool ownsLibrary, AppOutputSettings settings)
    {
        _options = options;
        Library = library;
        _ownsLibrary = ownsLibrary;
        _settings = settings;
        Themes = new ThemeStore(library);
        Sync = new CentralSync(this, options);
        // The theme is copied into the live state when a slide goes live: editing or deleting a theme during the
        // service never changes what the audience sees; it takes effect at the next navigation.
        Show = new ShowController(new ShowOptions(ThemeResolver: Themes.Get), new LibraryUsageSink(library));
        _serverDataDirectory = options.ServerDataDirectory ?? Path.Combine(Path.GetDirectoryName(library.Path) ?? ".", "server");
        _status = new AppStatus(new AppEngineStatus(SupervisorState.Stopped, null, null), [], new AppNdiStatus(true, 0, 0, null), new AppRemoteStatus(false, null, null, 0));
    }

    /// <summary>The library.</summary>
    public LibraryDatabase Library { get; }

    /// <summary>The single source of truth for what is live (G-6).</summary>
    public ShowController Show { get; }

    /// <summary>The themes in memory (the scene path never reads SQLite).</summary>
    public ThemeStore Themes { get; }

    /// <summary>Library sync with a central server (never on the cue path).</summary>
    public CentralSync Sync { get; }

    /// <summary>Preview pictures (empty when the engine is not running).</summary>
    public PreviewHub Preview => _preview;

    /// <summary>The engine and gateways, or null when disabled or when they could not be started.</summary>
    public PresentationOutputs? Outputs => _outputs;

    /// <summary>The remote server, or null when it does not run (see <see cref="Status"/> for why).</summary>
    public RemoteServer? Server => _server;

    /// <summary>The output settings in effect.</summary>
    public AppOutputSettings OutputSettings => _settings;

    /// <summary>The current status of all parts.</summary>
    public AppStatus Status => _status;

    /// <summary>Raised (from any thread) when <see cref="Status"/> changed. Handlers must be quick.</summary>
    public event Action? StatusChanged;

    /// <summary>Raised when a device paired, a client connected or disconnected, or the server was (re)started.</summary>
    public event Action? RemoteChanged;

    /// <summary>Opens the library and starts everything that is enabled. Never throws for engine, NDI or network problems.</summary>
    public static async Task<PfcApplication> StartAsync(PfcApplicationOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new PfcApplicationOptions();
        bool owns = options.ExistingLibrary is null;
        LibraryDatabase db = options.ExistingLibrary ?? await LibraryBootstrap.OpenAsync(options.LibraryPath, cancellationToken).ConfigureAwait(false);
        PfcApplication? app = null;
        try
        {
            AppText.SetLanguage(AppSettings.LanguageIn(await db.Settings.GetAllAsync(cancellationToken).ConfigureAwait(false)));
            AppOutputSettings settings = options.OutputSettings ?? await AppSettings.LoadOutputSettingsAsync(db, cancellationToken).ConfigureAwait(false);
            app = new PfcApplication(options, db, owns, settings);
            await app.StartPartsAsync(cancellationToken).ConfigureAwait(false);
            return app;
        }
        catch
        {
            if (app is not null)
            {
                await app.DisposeAsync().ConfigureAwait(false);
            }
            else if (owns)
            {
                db.Dispose();
            }

            throw;
        }
    }

    private async Task StartPartsAsync(CancellationToken cancellationToken)
    {
        await Themes.ReloadAsync(cancellationToken).ConfigureAwait(false);
        if (_options.EnableEngine)
        {
            await StartEngineAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            _engineProblem = AppText.Get("EngineDisabled");
        }

        if (_options.EnableRemote)
        {
            (string? stored, int port) = await AppSettings.LoadRemoteSettingsAsync(Library, cancellationToken).ConfigureAwait(false);
            _configuredPort = _options.Port ?? port;
            if (_options.BindAddress is { } explicitBind)
            {
                _configuredBind = explicitBind;
            }
            else if (IPAddress.TryParse(stored, out IPAddress? storedBind))
            {
                _configuredBind = storedBind;
            }
            else
            {
                _bindIsAuto = true;
            }

            await StartRemoteAsync(cancellationToken).ConfigureAwait(false);
            NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        }
        else
        {
            _remoteProblem = AppText.Get("RemoteDisabled");
        }

        if (_options.LoadLastService)
        {
            await LoadLastServiceAsync(cancellationToken).ConfigureAwait(false);
        }

        RefreshStatus();
        await Sync.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ engine and outputs

    /// <summary>
    /// A window opens only when the operator switched it on AND chose a monitor (explicitly: there is no default monitor,
    /// the engine never substitutes one). <c>--audience-windowed</c> is the developer switch that opens a normal audience
    /// window on the first monitor without any setting.
    /// </summary>
    private OutputPlanOptions PlanOptions(AppOutputSettings s)
    {
        static OutputRoute Route(AppOutputRoute r) => new(
            r is { ScreenEnabled: true, MonitorIndex: { } index } ? new ScreenTarget(index, Rect: r.MonitorRect, MonitorName: r.MonitorName, Layout: r.MonitorLayout) : null,
            r.NdiEnabled ? r.NdiName : null);
        OutputRoute audience = Route(s.Audience);
        return new OutputPlanOptions
        {
            Audience = _options.AudienceScreenWindowed ? audience with { Screen = new ScreenTarget(Fullscreen: false, Windowed: true) } : audience,
            Stream = Route(s.Stream),
            Stage = Route(s.Stage),
        };
    }

    private static SceneOptions SceneOptionsFor(AppOutputSettings s) => new(s.LogoImagePath);

    private static BridgeOptions BridgeOptionsFor(AppOutputSettings s) => new()
    {
        FadeSlideChanges = s.DefaultTransition == "fade",
        FadeMilliseconds = (uint)s.TransitionMilliseconds,
    };

    private async Task StartEngineAsync(CancellationToken cancellationToken)
    {
        if (BinaryLocator.FindEngine(_options.EnginePath) is null)
        {
            _engineProblem = AppText.Get("EngineMissing");
            return;
        }

        try
        {
            var sup = new EngineSupervisorOptions { Client = new EngineClientOptions { EnginePath = _options.EnginePath } };
            var gateways = new NdiGatewayHostOptions
            {
                GatewayPath = _options.GatewayPath,
                DryRun = _options.GatewayDryRun,
                RuntimeDownloadHint = AppText.Get("NdiRuntimeHint"),
            };
            _outputs = await PresentationOutputs.StartAsync(
                new PresentationOutputsOptions
                {
                    Plan = PlanOptions(_settings),
                    Supervisor = sup,
                    Gateways = gateways,
                    StartGateways = _options.StartGateways,
                    FontDirs = _options.FontDirs,
                    RingParent = _options.RingParent,
                    Log = _options.Log,
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            _engineProblem = AppText.Format("EngineStartFailed", ex.Message);
            return;
        }

        _preview = new PreviewHub(_outputs);
        _bridge = _outputs.Connect(Show, Themes.Get, SceneOptionsFor(_settings), BridgeOptionsFor(_settings));
        _outputs.Engine.StateChanged += _ => RefreshStatus();
        _outputs.Engine.OutputStatusChanged += OnEngineOutputStatus;
        _outputs.Engine.MonitorsChanged += _ => MonitorsChanged?.Invoke();
        _outputs.GatewaysReplaced += () =>
        {
            HookGateways();
            RefreshStatus();
        };
        HookGateways();
    }

    /// <summary>The monitors the engine itself sees (what <c>monitor_index</c> and the rectangle refer to), or empty while it did not report.</summary>
    public IReadOnlyList<EngineMonitor> EngineMonitors =>
        _outputs?.Engine.Monitors is { } m
            ? m.Monitors_.Select(x => new EngineMonitor(x.Index, x.Name, x.X, x.Y, (int)x.Width, (int)x.Height, x.Scale, x.Primary)).ToList()
            : [];

    /// <summary>Raised when the engine reported its monitors (after every start and on request).</summary>
    public event Action? MonitorsChanged;

    /// <summary>Raised after the operator closed the window of an output with Esc/Alt+F4: its setting was switched off.</summary>
    public event Action<OutputProfile>? ScreenClosed;

    /// <summary>Starts a new engine at once (Outputs screen, red status item); also leaves the slow retry of a failed engine.</summary>
    public void RestartEngine()
    {
        _engineProblem = null;
        if (_outputs is not null)
        {
            _outputs.Engine.RestartNow();
        }

        RefreshStatus();
    }

    private void OnEngineOutputStatus(OutputStatusInfo info)
    {
        RefreshStatus();
        // The operator closed a window (primary monitor: Esc or Alt+F4): it is off now, like a switch that was
        // turned off, so the UI shows it as off and one click brings it back.
        if (OutputPlan.Ids.ProfileOfScreen(info.OutputId) is { } output
            && info.State == Pfc.Engine.V1.OutputState.Stopped
            && info.Message == "window closed"
            && !(_options.AudienceScreenWindowed && output == OutputProfile.Audience))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await ChangeOutputSettingsAsync(s => s.WithScreen(output, on: false), CancellationToken.None).ConfigureAwait(false);
                    ScreenClosed?.Invoke(output);
                }
                catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or IOException)
                {
                    _options.Log?.Invoke($"could not switch the {output} screen off: {ex.Message}");
                }
            });
        }
    }

    private void HookGateways()
    {
        NdiGatewayHost? g = _outputs?.Gateways;
        if (g is null || ReferenceEquals(g, _hookedGateways))
        {
            return;
        }

        _hookedGateways = g;
        g.StatusChanged += _ => RefreshStatus();
    }

    /// <summary>Re-reads the themes from the library (after the operator saved or deleted one). What is live does not change; the new theme applies from the next slide that goes live.</summary>
    public Task ReloadThemesAsync(CancellationToken cancellationToken = default) => Themes.ReloadAsync(cancellationToken);

    /// <summary>
    /// Applies output settings: per output its screen and NDI source, the transition, the logo. Idempotent; settings that
    /// did not change cost nothing. The caller persists them (the desktop UI does).
    /// </summary>
    public Task ApplyOutputSettingsAsync(AppOutputSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return ChangeOutputSettingsAsync(_ => settings, cancellationToken);
    }

    /// <summary>
    /// Switches the window of one output on (on the monitor in effect) or off. Everything else stays as it is by then, so a
    /// window the operator closed meanwhile does not come back.
    /// </summary>
    public Task SwitchScreenAsync(OutputProfile output, bool on, CancellationToken cancellationToken = default) =>
        ChangeOutputSettingsAsync(s => s.WithScreen(output, on), cancellationToken);

    /// <summary>Switches the NDI source of one output on or off; everything else stays as it is by then.</summary>
    public Task SwitchNdiAsync(OutputProfile output, bool on, CancellationToken cancellationToken = default) =>
        ChangeOutputSettingsAsync(s => s.WithNdi(output, on), cancellationToken);

    // The change is made from the settings in effect once it is its turn: two windows closed right after each other both stay closed.
    private async Task ChangeOutputSettingsAsync(Func<AppOutputSettings, AppOutputSettings> change, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            AppOutputSettings old = _settings;
            AppOutputSettings settings = change(old);
            if (old == settings)
            {
                return;
            }

            _settings = settings;
            if (_outputs is not null)
            {
                bool plan = old.Audience != settings.Audience || old.Stream != settings.Stream || old.Stage != settings.Stage;
                bool scene = old.LogoImagePath != settings.LogoImagePath
                    || old.DefaultTransition != settings.DefaultTransition
                    || old.TransitionMilliseconds != settings.TransitionMilliseconds;
                if (plan)
                {
                    await _outputs.ApplyPlanAsync(PlanOptions(settings), cancellationToken).ConfigureAwait(false);
                }

                if (scene)
                {
                    _bridge?.Dispose();
                    _bridge = _outputs.Connect(Show, Themes.Get, SceneOptionsFor(settings), BridgeOptionsFor(settings));
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        RefreshStatus();
    }

    // ------------------------------------------------------------------ remote server

    private async Task StartRemoteAsync(CancellationToken cancellationToken)
    {
        IPAddress? bind = _configuredBind;
        if (bind is null)
        {
            bind = NetworkSelector.PickDefault();
            if (bind is null)
            {
                _remoteProblem = AppText.Get("NoNetwork");
                return;
            }
        }
        else if (!NetworkSelector.IsLocal(bind))
        {
            _remoteProblem = AppText.Format("AddressNotLocal", bind);
            return;
        }

        var options = new RemoteServerOptions
        {
            BindAddress = bind,
            Port = _configuredPort,
            ServerName = _options.ServerName,
            DataDirectory = _serverDataDirectory,
            PairingApprover = _options.PairingApprover,
            AllowUnapprovedPairing = _options.AllowUnapprovedPairing,
            FixedPairingCode = _options.FixedPairingCode,
            Advertiser = _options.AdvertiseMdns ? new MdnsServiceAdvertiser() : NullServiceAdvertiser.Instance,
        };
        var server = new RemoteServer(options, Show, new StorageRemoteDeviceStore(Library.Devices));
        server.ConnectedClientsChanged += OnRemoteChanged;
        server.DevicePaired += _ => OnRemoteChanged();
        server.PairingAttemptsChanged += OnRemoteChanged;
        try
        {
            await server.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Net.Sockets.SocketException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            await server.DisposeAsync().ConfigureAwait(false);
            string reason = ex.InnerException?.Message ?? ex.Message;
            _remoteProblem = AppText.Format("RemoteStartFailed", bind, _configuredPort, reason);
            return;
        }

        _server = server;
        _remoteProblem = null;
    }

    private void OnRemoteChanged()
    {
        RefreshStatus();
        RemoteChanged?.Invoke();
    }

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        // A card came up or the address changed: try again when the server is not running (debounced).
        if (Volatile.Read(ref _disposed) != 0 || _server is not null)
        {
            return;
        }

        _networkDebounce?.Dispose();
        _networkDebounce = new System.Threading.Timer(_ => _ = RetryRemoteAsync(), null, TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
    }

    private async Task RetryRemoteAsync()
    {
        try
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_server is null && Volatile.Read(ref _disposed) == 0 && _options.EnableRemote)
                {
                    await StartRemoteAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
            finally
            {
                _gate.Release();
            }

            OnRemoteChanged();
        }
        catch (ObjectDisposedException)
        {
            // Shut down meanwhile.
        }
    }

    /// <summary>
    /// Stores and applies the remote-server address and port (null address = automatic). The server is restarted; paired
    /// devices stay paired (they pin the certificate, which is kept).
    /// </summary>
    public async Task ApplyRemoteSettingsAsync(string? bindAddress, int port, CancellationToken cancellationToken = default)
    {
        IPAddress? bind = null;
        if (!string.IsNullOrWhiteSpace(bindAddress) && !IPAddress.TryParse(bindAddress, out bind))
        {
            throw new ArgumentException("Not an IP address.", nameof(bindAddress));
        }

        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        await Library.Settings.SetAsync(AppSettings.RemoteBindAddress, bind?.ToString() ?? string.Empty, cancellationToken).ConfigureAwait(false);
        await Library.Settings.SetAsync(AppSettings.RemotePort, port.ToString(System.Globalization.CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RemoteServer? old = _server;
            _server = null;
            if (old is not null)
            {
                await old.DisposeAsync().ConfigureAwait(false);
            }

            _configuredBind = bind;
            _bindIsAuto = bind is null;
            _configuredPort = port;
            await StartRemoteAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        OnRemoteChanged();
    }

    /// <summary>True when the server address follows the first LAN interface (no address configured).</summary>
    public bool RemoteAddressIsAutomatic => _bindIsAuto;

    /// <summary>
    /// Opens a pairing window (six digits, two minutes) for a device that will get <paramref name="role"/>.
    /// Throws <see cref="InvalidOperationException"/> with the reason when the server does not run.
    /// </summary>
    public Server.PairingOffer BeginPairing(string role)
    {
        RemoteServer server = _server ?? throw new InvalidOperationException(_remoteProblem ?? AppText.Get("RemoteNotRunning"));
        return server.BeginPairing(role);
    }

    // ------------------------------------------------------------------ service loading

    /// <summary>Loads the service that was open last (or the newest one) into the show; does nothing when there is none.</summary>
    public async Task<bool> LoadLastServiceAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ServiceSummary> all = await Library.Services.ListAsync(cancellationToken).ConfigureAwait(false);
        if (all.Count == 0)
        {
            return false;
        }

        string? last = await Library.Settings.GetAsync(AppSettings.LastServiceId, cancellationToken).ConfigureAwait(false);
        long id = long.TryParse(last, out long l) && all.Any(s => s.Id == l) ? l : all[0].Id;
        return await LoadServiceAsync(id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Compiles a stored service and loads it into the show (what is live stays on screen).</summary>
    public async Task<bool> LoadServiceAsync(long id, CancellationToken cancellationToken = default)
    {
        Service? service = await Library.Services.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (service is null)
        {
            return false;
        }

        CompiledService compiled = await Library.CompileServiceAsync(service, cancellationToken).ConfigureAwait(false);
        Show.Execute(new ServiceLoad(compiled), CommandOrigin.System);
        await Library.Settings.SetAsync(AppSettings.LastServiceId, id.ToString(System.Globalization.CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        return true;
    }

    // ------------------------------------------------------------------ status

    /// <summary>Computes the status again and raises <see cref="StatusChanged"/> when something visible changed.</summary>
    public void RefreshStatus()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        bool changed;
        lock (_statusGate)
        {
            RemoteServer? server = _server;
            var remote = new AppRemoteStatus(server is not null, server?.Endpoint, server is null ? _remoteProblem : null, server?.ConnectedClients.Count ?? 0);
            OutputPlan plan = _outputs?.Plan ?? PlaceholderPlan();
            AppStatus next = StatusBuilder.Build(plan, _outputs?.Engine, _outputs?.Gateways, _engineProblem, remote);
            changed = next.Signature != _statusSignature;
            _statusSignature = next.Signature;
            _status = next;
        }

        if (changed)
        {
            StatusChanged?.Invoke();
        }
    }

    private OutputPlan PlaceholderPlan()
    {
        // The engine is not running: describe the outputs that would exist, so the UI can show why they are red.
        using RingDirectory rings = RingDirectory.Create(_options.RingParent);
        return OutputPlan.CreateDefault(rings, PlanOptions(_settings));
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        // A running sync stops before anything it uses goes away.
        await Sync.StopAsync().ConfigureAwait(false);
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        _networkDebounce?.Dispose();
        // First: no UI tick may read a preview ring while the rings are unmapped below.
        _preview.Dispose();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_server is not null)
            {
                await _server.DisposeAsync().ConfigureAwait(false);
                _server = null;
            }

            _bridge?.Dispose();
            _bridge = null;
            if (_outputs is not null)
            {
                await _outputs.DisposeAsync().ConfigureAwait(false);
                _outputs = null;
            }
        }
        finally
        {
            _gate.Release();
        }

        Show.Dispose();
        if (_ownsLibrary)
        {
            Library.Dispose();
        }
    }
}
