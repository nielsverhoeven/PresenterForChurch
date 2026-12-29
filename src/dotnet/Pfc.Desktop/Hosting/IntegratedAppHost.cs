// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Pfc.App;
using Pfc.Contracts;
using Pfc.Domain;
using Pfc.Server;
using Pfc.Show;
using Pfc.Storage;
using Pfc.Desktop.Resources;
using Pfc.Sync;

namespace Pfc.Desktop.Hosting;

/// <summary>
/// The real host: <see cref="PfcApplication"/> (engine, NDI gateways, preview rings, remote server) behind the interfaces of
/// the operator UI. Nothing in here does I/O on the UI thread; everything that can block lives in <c>Pfc.App</c>.
/// </summary>
public sealed class IntegratedAppHost : IAppHost, IThemeAwareHost
{
    /// <summary>How long the operator has to answer a pairing request before it is refused.</summary>
    public static readonly TimeSpan PairingPromptTimeout = TimeSpan.FromSeconds(60);

    private readonly PfcApplication _app;
    private readonly AppPreviewSource _preview;
    private readonly AppOutputHost _outputs;
    private readonly AppRemoteHost _remote;
    private readonly AppSyncHost _sync;

    private IntegratedAppHost(PfcApplication app, AppRemoteHost remote)
    {
        _app = app;
        _preview = new AppPreviewSource(app);
        _outputs = new AppOutputHost(app);
        _remote = remote;
        _sync = new AppSyncHost(app);
    }

    /// <summary>The composition root.</summary>
    public PfcApplication Application => _app;

    /// <inheritdoc />
    public ShowController Show => _app.Show;

    /// <inheritdoc />
    public LibraryDatabase Library => _app.Library;

    /// <inheritdoc />
    public IPreviewSource Preview => _preview;

    /// <inheritdoc />
    public IOutputHost Outputs => _outputs;

    /// <inheritdoc />
    public IRemoteHost Remote => _remote;

    /// <inheritdoc />
    public ISyncHost Sync => _sync;

    /// <summary>Supplies the monitors (from the main window's screens); set once the window exists.</summary>
    public Func<IReadOnlyList<MonitorInfo>>? MonitorProvider
    {
        get => _outputs.MonitorProvider;
        set => _outputs.MonitorProvider = value;
    }

    /// <summary>Creates the host: opens the library and starts engine, gateways and server (each may fail without failing the host).</summary>
    public static async Task<IAppHost> CreateAsync(DesktopOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        LibraryDatabase db = await DesktopBootstrap.OpenLibraryAsync(options, cancellationToken).ConfigureAwait(false);
        try
        {
            if (options.Demo && (await db.Songs.CountAsync(cancellationToken).ConfigureAwait(false)) == 0)
            {
                DemoContent.SeedResult seeded = await DemoContent.SeedAsync(db, cancellationToken).ConfigureAwait(false);
                await db.Settings.SetAsync(AppSettings.LastServiceId, seeded.ServiceId.ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
            }

            var remote = new AppRemoteHost();
            PfcApplication app = await PfcApplication.StartAsync(
                new PfcApplicationOptions
                {
                    ExistingLibrary = db,
                    LoadLastService = false, // the operator UI opens the service itself (its workspace owns the open service)
                    AudienceScreenWindowed = options.AudienceWindowed,
                    BindAddress = System.Net.IPAddress.TryParse(options.Bind, out System.Net.IPAddress? bind) ? bind : null,
                    Port = options.Port,
                    PairingApprover = remote.ApproveAsync,
                    Log = Services.AppLog.Write,
                },
                cancellationToken).ConfigureAwait(false);
            remote.Attach(app);
            return new IntegratedAppHost(app, remote);
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public Task ThemesChangedAsync() => _app.ReloadThemesAsync();

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _remote.Detach();
        await _app.DisposeAsync().ConfigureAwait(false);
        _app.Library.Dispose();
        _remote.Dispose();
    }
}

internal sealed class AppPreviewSource(PfcApplication app) : IPreviewSource
{
    public bool TryGetSize(PreviewProfile profile, out int width, out int height) =>
        app.Preview.TryGetSize(Map(profile), out width, out height);

    public bool TryCopyNewest(PreviewProfile profile, long afterFrameId, Span<byte> destination, out PreviewFrameInfo info)
    {
        bool ok = app.Preview.TryCopyNewest(Map(profile), afterFrameId, destination, out PreviewFrame f);
        info = ok ? new PreviewFrameInfo(f.Width, f.Height, f.Stride, f.FrameId, f.HasAlpha) : default;
        return ok;
    }

    public TimeSpan HeartbeatAge(PreviewProfile profile) => app.Preview.SinceHeartbeat(Map(profile));

    private static PreviewKind Map(PreviewProfile p) => p switch
    {
        PreviewProfile.Stream => PreviewKind.Stream,
        PreviewProfile.Stage => PreviewKind.Stage,
        _ => PreviewKind.Audience,
    };
}

internal sealed class AppOutputHost : IOutputHost
{
    private readonly PfcApplication _app;

    public AppOutputHost(PfcApplication app)
    {
        _app = app;
        app.StatusChanged += () => Changed?.Invoke();
        app.MonitorsChanged += () => Changed?.Invoke();
        app.ScreenClosed += output => ScreenClosed?.Invoke(output);
    }

    public event Action<Pfc.Engine.Client.OutputProfile>? ScreenClosed;

    public void RestartEngine() => _app.RestartEngine();

    public Func<IReadOnlyList<MonitorInfo>>? MonitorProvider { get; set; }

    public event Action? Changed;

    public IReadOnlyList<OutputInfo> Outputs =>
        _app.Status.Outputs
            .Select(o => new OutputInfo(o.Id, o.Name, o.IsNdi ? OutputKind.Ndi : OutputKind.Display, o.Profile, o.Width, o.Height, o.FrameRate, Map(o.State), o.Message))
            .ToList();

    public NdiSummary Ndi
    {
        get
        {
            AppNdiStatus n = _app.Status.Ndi;
            return new NdiSummary(n.RuntimeAvailable, n.SourceCount, n.ReceiverCount, n.Message);
        }
    }

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        // The engine's own list is the truth (its index and rectangle are what a window is matched with);
        // before it reported (or without an engine) the screens of the main window are the best guess.
        IReadOnlyList<EngineMonitor> engine = _app.EngineMonitors;
        if (engine.Count > 0)
        {
            return engine
                .Select(m => new MonitorInfo(
                    m.Index.ToString(CultureInfo.InvariantCulture),
                    string.IsNullOrWhiteSpace(m.Name) ? $"#{m.Index}" : $"#{m.Index} {m.Name}" + (m.Primary ? " (primary)" : string.Empty),
                    m.Width, m.Height, m.Primary, m.X, m.Y, m.Name ?? string.Empty))
                .ToList();
        }

        return MonitorProvider?.Invoke() ?? [];
    }

    public Task ApplyAsync(OutputSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return _app.ApplyOutputSettingsAsync(
            new AppOutputSettings
            {
                Audience = Route(settings.Audience),
                Stream = Route(settings.Stream),
                Stage = Route(settings.Stage),
                DefaultTransition = settings.DefaultTransition,
                TransitionMilliseconds = settings.TransitionMilliseconds,
                LogoImagePath = settings.LogoImagePath,
            },
            cancellationToken);
    }

    public Task SwitchAsync(Pfc.Engine.Client.OutputProfile output, OutputKind kind, bool enabled, CancellationToken cancellationToken = default) =>
        kind == OutputKind.Ndi ? _app.SwitchNdiAsync(output, enabled, cancellationToken) : _app.SwitchScreenAsync(output, enabled, cancellationToken);

    private static AppOutputRoute Route(OutputRouteSettings r)
    {
        (int? monitor, Pfc.Engine.Client.MonitorRect? rect) = AppSettings.ParseMonitor(r.MonitorId, r.MonitorRect, r.MonitorLayout);
        return new AppOutputRoute(r.NdiName, r.NdiEnabled, r.ScreenEnabled, monitor, rect, rect is null ? null : r.MonitorName, rect is null ? null : r.MonitorLayout);
    }

    private static OutputState Map(AppOutputState s) => s switch
    {
        AppOutputState.Ok => OutputState.Ok,
        AppOutputState.Warning => OutputState.Warning,
        AppOutputState.Error => OutputState.Error,
        _ => OutputState.Off,
    };
}

internal sealed class AppSyncHost : ISyncHost
{
    private readonly PfcApplication _app;

    public AppSyncHost(PfcApplication app)
    {
        _app = app;
        app.Sync.Changed += () => Changed?.Invoke();
        app.Sync.LibraryChanged += _ => LibraryChanged?.Invoke();
        app.Sync.LoadedServiceChanged += id => LoadedServiceChanged?.Invoke(id);
    }

    public event Action? Changed;

    public event Action? LibraryChanged;

    public event Action<long>? LoadedServiceChanged;

    public bool IsAvailable => _app.Sync.Enabled;

    public SyncStatus Status
    {
        get
        {
            CentralSyncState s = _app.Sync.State;
            return new SyncStatus(s.Phase != CentralSyncPhase.NotConnected, s.Phase == CentralSyncPhase.Syncing, s.ServerName, s.CanWrite,
                s.SyncOnStart, s.PushChanges, s.LastReport is { } r ? Summary(r) : null, s.PreferredLanguage);
        }
    }

    public Task ConnectAsync(string serverAddress, string enrolmentCode, CancellationToken cancellationToken = default) =>
        _app.Sync.ConnectAsync(serverAddress, enrolmentCode, null, cancellationToken);

    public Task DisconnectAsync(CancellationToken cancellationToken = default) => _app.Sync.DisconnectAsync(cancellationToken);

    public Task SyncNowAsync(CancellationToken cancellationToken = default) => _app.Sync.SyncNowAsync(cancellationToken);

    public Task SetSyncOnStartAsync(bool value, CancellationToken cancellationToken = default) => _app.Sync.SetSyncOnStartAsync(value, cancellationToken);

    public Task SetPushChangesAsync(bool value, CancellationToken cancellationToken = default) => _app.Sync.SetPushAsync(value, cancellationToken);

    private const int MaxDetailLines = 20;

    internal static SyncSummary Summary(SyncReport r)
    {
        List<string> lines =
        [
            .. r.Conflicts.Select(c => Loc.Format("Central.ConflictLine", c.Name, c.CopyName)),
            .. r.Skipped.Select(s => $"{s.Name}: {s.Reason}"),
            .. r.Errors.Skip(1),
        ];
        if (lines.Count > MaxDetailLines)
        {
            int more = lines.Count - (MaxDetailLines - 1);
            lines.RemoveRange(MaxDetailLines - 1, more);
            lines.Add(Loc.Format("Central.More", more));
        }

        return new(r.FinishedAt, r.Pulled + r.Updated, r.Deleted, r.Pushed, r.Conflicts.Count, r.Skipped.Count, r.Errors.Count > 0 ? r.Errors[0] : null, lines);
    }
}

internal sealed class AppRemoteHost : IRemoteHost, IDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private PfcApplication? _app;
    private TaskCompletionSource<bool>? _answer;
    private PairingRequestInfo? _pending;

    public event Action? Changed;

    public PairingRequestInfo? PendingPairing
    {
        get { lock (_gate) { return _pending; } }
    }

    public IReadOnlyList<RemotePairingAttempt> PairingAttempts =>
        _app?.Server?.PairingAttempts.Select(a => new RemotePairingAttempt(a.Address, a.Requests, a.WrongCodes, a.Blocked)).ToList() ?? [];

    public string? StatusMessage => _app?.Status.Remote.Message;

    public string? ListeningOn => _app?.Status.Remote.Endpoint?.ToString();

    public IReadOnlyList<ConnectedClient> ConnectedClients =>
        _app?.Server?.ConnectedClients
            .Select(c => new ConnectedClient(c.DeviceId, c.DeviceName, ToRole(c.Role), c.ConnectedAt))
            .ToList() ?? [];

    public void Attach(PfcApplication app)
    {
        _app = app;
        app.RemoteChanged += Raise;
        app.StatusChanged += Raise;
    }

    public void Detach()
    {
        if (_app is { } a)
        {
            a.RemoteChanged -= Raise;
            a.StatusChanged -= Raise;
        }

        RespondToPairing(false);
    }

    public void Dispose() => _oneAtATime.Dispose();

    public Task<Hosting.PairingOffer> BeginPairingAsync(RemoteRole role, CancellationToken cancellationToken = default)
    {
        PfcApplication app = _app ?? throw new InvalidOperationException("The application is not running.");
        Server.PairingOffer offer = app.BeginPairing(ToRoleName(role));
        return Task.FromResult(new Hosting.PairingOffer(offer.Code, offer.ExpiresAt, offer.QrPayload));
    }

    public Task CancelPairingAsync(CancellationToken cancellationToken = default)
    {
        _app?.Server?.CancelPairing();
        return Task.CompletedTask;
    }

    public async Task<IReadOnlyList<RemoteDevice>> GetPairedDevicesAsync(CancellationToken cancellationToken = default) =>
        _app is null ? [] : await _app.Library.Devices.ListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<bool> RevokeAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        if (_app is null)
        {
            return false;
        }

        bool ok = _app.Server is { } server
            ? await server.RevokeDeviceAsync(deviceId, cancellationToken).ConfigureAwait(false)
            : await _app.Library.Devices.RevokeAsync(deviceId, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
        Raise();
        return ok;
    }

    public void RespondToPairing(bool allow)
    {
        TaskCompletionSource<bool>? tcs;
        lock (_gate)
        {
            tcs = _answer;
        }

        tcs?.TrySetResult(allow);
    }

    /// <summary>The server's approval hook: shows the request to the operator and waits (throws TimeoutException after the timeout).</summary>
    public async ValueTask<bool> ApproveAsync(PairingRequest request, CancellationToken cancellationToken)
    {
        await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                _answer = tcs;
                _pending = new PairingRequestInfo(request.DeviceName, request.Platform, request.Role, DateTimeOffset.UtcNow + IntegratedAppHost.PairingPromptTimeout,
                    request.RemoteAddress, request.CheckCode, request.RequestsForCode);
            }

            Raise();
            try
            {
                // No answer in time throws TimeoutException: the server tells the phone "nobody answered", which is not a refusal.
                return await tcs.Task.WaitAsync(IntegratedAppHost.PairingPromptTimeout, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                lock (_gate)
                {
                    _answer = null;
                    _pending = null;
                }

                Raise();
            }
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private void Raise() => Changed?.Invoke();

    private static string ToRoleName(RemoteRole role) => role switch
    {
        RemoteRole.Operator => Roles.Operator,
        RemoteRole.StageViewer => Roles.StageViewer,
        _ => Roles.Remote,
    };

    private static RemoteRole ToRole(string role) => role switch
    {
        Roles.Operator => RemoteRole.Operator,
        Roles.StageViewer => RemoteRole.StageViewer,
        _ => RemoteRole.Remote,
    };
}
