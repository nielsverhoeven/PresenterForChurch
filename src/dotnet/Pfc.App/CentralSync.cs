// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Contracts;
using Pfc.Sync;

namespace Pfc.App;

/// <summary>Where the connection with the central server stands.</summary>
public enum CentralSyncPhase
{
    /// <summary>No server is set up.</summary>
    NotConnected,

    /// <summary>Set up, not busy.</summary>
    Connected,

    /// <summary>A sync is running.</summary>
    Syncing,
}

/// <summary>What the UI shows about library sync.</summary>
public sealed record CentralSyncState(
    CentralSyncPhase Phase,
    string? ServerName = null,
    string? ServerUrl = null,
    bool CanWrite = false,
    bool SyncOnStart = true,
    bool PushChanges = false,
    SyncReport? LastReport = null,
    DateTimeOffset? LastSyncAt = null,
    string? PreferredLanguage = null);

/// <summary>
/// Library sync as the application offers it: connect, sync, settings. Runs in the background and never touches what is live
/// (G-5, G-6): after a sync the themes in memory are reloaded, and a change of the loaded service is only announced.
/// </summary>
#pragma warning disable CA1001 // the token source has no timer and lives as long as the application
public sealed class CentralSync
#pragma warning restore CA1001
{
    private readonly PfcApplication _app;
    private readonly PfcApplicationOptions _options;
    private readonly SyncEngine _engine;
    private readonly HttpMessageHandler _handler;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private Task<SyncReport>? _running;
    private Task _startUp = Task.CompletedTask;
    private volatile CentralSyncState _state = new(CentralSyncPhase.NotConnected);

    internal CentralSync(PfcApplication app, PfcApplicationOptions options)
    {
        _app = app;
        _options = options;
        _handler = options.SyncHttpHandler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) };
        _engine = new SyncEngine(app.Library, (url, token) => new CentralClient(new HttpClient(_handler, disposeHandler: false), url, token));
    }

    /// <summary>False when the application was started without sync.</summary>
    public bool Enabled => _options.EnableSync;

    /// <summary>The current state (memory only).</summary>
    public CentralSyncState State => _state;

    /// <summary>Raised (from any thread) when <see cref="State"/> changed.</summary>
    public event Action? Changed;

    /// <summary>Raised (from any thread) after a sync that added, changed or removed library items.</summary>
    public event Action<SyncReport>? LibraryChanged;

    /// <summary>Raised when a sync changed the stored form of the service that is loaded. The show is not touched; the UI may offer a reload.</summary>
    public event Action<long>? LoadedServiceChanged;

    /// <summary>The start-up sync (completed when there is none); for tests.</summary>
    internal Task StartUpSync => _startUp;

    internal async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!Enabled)
        {
            return;
        }

        await RefreshAsync(cancellationToken).ConfigureAwait(false);
        if (_state is { Phase: CentralSyncPhase.Connected, SyncOnStart: true })
        {
            _startUp = Task.Run(RunStartUpAsync, CancellationToken.None);
        }
    }

    private async Task RunStartUpAsync()
    {
        try
        {
            SyncReport report = await SyncNowAsync(_shutdown.Token).ConfigureAwait(false);
            foreach (string error in report.Errors)
            {
                _options.Log?.Invoke("library sync: " + error);
            }
        }
#pragma warning disable CA1031 // a background start-up task: every failure is only reported
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _options.Log?.Invoke("library sync failed: " + ex.Message);
        }
    }

    internal async Task StopAsync()
    {
        await _shutdown.CancelAsync().ConfigureAwait(false);
        await _engine.CancelAsync().ConfigureAwait(false);
        Task? running;
        lock (_gate)
        {
            running = _running;
        }

        if (running is not null)
        {
            await running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        await _startUp.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (_options.SyncHttpHandler is null)
        {
            _handler.Dispose();
        }
    }

    /// <summary>The device name a server shows for this computer.</summary>
    public static string DefaultDeviceName => Environment.MachineName;

    /// <summary>Connects to a server with an enrolment code.</summary>
    /// <exception cref="ArgumentException">The address is not allowed.</exception>
    /// <exception cref="CentralApiException">The server refused or cannot be reached.</exception>
    public async Task ConnectAsync(string serverUrl, string enrolmentCode, string? deviceName = null, CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        try
        {
            await _engine.ConnectAsync(serverUrl, enrolmentCode, deviceName ?? DefaultDeviceName, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await RefreshAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Forgets the server; the library stays.</summary>
    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        await _engine.DisconnectAsync(cancellationToken).ConfigureAwait(false);
        await RefreshAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Syncs now; joins the running sync when there is one.</summary>
    public Task<SyncReport> SyncNowAsync(CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        lock (_gate)
        {
            if (_running is not { IsCompleted: false })
            {
                _running = Task.Run(RunAsync, CancellationToken.None);
            }

            return _running.WaitAsync(cancellationToken);
        }
    }

    /// <summary>Switches "sync when the application starts".</summary>
    public async Task SetSyncOnStartAsync(bool value, CancellationToken cancellationToken = default)
    {
        await _engine.SetSyncOnStartAsync(value, cancellationToken).ConfigureAwait(false);
        await RefreshAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Switches "send my changes to the server".</summary>
    public async Task SetPushAsync(bool value, CancellationToken cancellationToken = default)
    {
        await _engine.SetPushAsync(value, cancellationToken).ConfigureAwait(false);
        await RefreshAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<SyncReport> RunAsync()
    {
        if (_state.Phase == CentralSyncPhase.Connected)
        {
            Publish(_state with { Phase = CentralSyncPhase.Syncing });
        }

        try
        {
            SyncReport report;
            try
            {
                report = await _engine.SyncAsync(null, _shutdown.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!_shutdown.IsCancellationRequested)
            {
                // Stopped half-way (disconnect, connecting again): what was applied already must still show.
                await ReloadAsync(_shutdown.Token).ConfigureAwait(false);
                throw;
            }

            await ApplyAsync(report, _shutdown.Token).ConfigureAwait(false);
            return report;
        }
        finally
        {
            if (!_shutdown.IsCancellationRequested)
            {
                await RefreshAsync(CancellationToken.None, running: false).ConfigureAwait(false);
            }
        }
    }

    /// <summary>After a stopped run there is no report: everything that could have changed is read again.</summary>
    private async Task ReloadAsync(CancellationToken cancellationToken)
    {
        await _app.ReloadThemesAsync(cancellationToken).ConfigureAwait(false);
        LibraryChanged?.Invoke(new SyncReport());
        if (_app.Show.Service?.ServiceId is { } loaded)
        {
            LoadedServiceChanged?.Invoke(loaded);
        }
    }

    private async Task ApplyAsync(SyncReport report, CancellationToken cancellationToken)
    {
        SyncCounts themes = report.Of(ItemKinds.Theme);
        if (themes.Pulled + themes.Updated + themes.Deleted > 0 || report.Of(ItemKinds.Media).Updated > 0)
        {
            await _app.ReloadThemesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (report.Pulled + report.Updated + report.Deleted > 0)
        {
            LibraryChanged?.Invoke(report);
        }

        if (_app.Show.Service?.ServiceId is { } loaded && report.ChangedServiceIds.Contains(loaded))
        {
            LoadedServiceChanged?.Invoke(loaded);
        }
    }

    private async Task RefreshAsync(CancellationToken cancellationToken, bool? running = null)
    {
        SyncConnectionSettings s = await _engine.GetSettingsAsync(cancellationToken).ConfigureAwait(false);
        bool busy;
        lock (_gate)
        {
            busy = running ?? _running is { IsCompleted: false };
        }

        CentralSyncPhase phase = !s.IsConnected ? CentralSyncPhase.NotConnected : busy ? CentralSyncPhase.Syncing : CentralSyncPhase.Connected;
        Publish(new CentralSyncState(phase, s.ServerName, s.ServerUrl, s.CanWrite, s.SyncOnStart, s.PushChanges, s.LastReport, s.LastSyncAt, s.PreferredLanguage));
    }

    private void Publish(CentralSyncState state)
    {
        _state = state;
        Changed?.Invoke();
    }

    private void RequireEnabled()
    {
        if (!Enabled)
        {
            throw new InvalidOperationException("Library sync is disabled.");
        }
    }
}
