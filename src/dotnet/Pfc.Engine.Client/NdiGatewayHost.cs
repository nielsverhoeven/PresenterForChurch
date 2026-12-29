// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;

namespace Pfc.Engine.Client;

/// <summary>State of one gateway process, for the Outputs screen and the status bar (design 03, failure table).</summary>
public enum GatewayState
{
    /// <summary>Not started yet, or stopped by the host.</summary>
    Stopped,

    /// <summary>The process is starting.</summary>
    Starting,

    /// <summary>Sending (or, in dry-run mode, consuming).</summary>
    Running,

    /// <summary>The process ended unexpectedly; it is started again within a second.</summary>
    Restarting,

    /// <summary>The NDI runtime is not installed. Non-fatal: screen outputs keep working; the host retries slowly.</summary>
    RuntimeMissing,

    /// <summary>The gateway program was not found or cannot be started.</summary>
    Failed,
}

/// <summary>Status of one gateway.</summary>
/// <param name="Name">NDI source name.</param>
/// <param name="State">State.</param>
/// <param name="Message">Human-readable detail, for example the download hint when the runtime is missing.</param>
/// <param name="Restarts">How many times it was started again.</param>
public sealed record GatewayStatus(string Name, GatewayState State, string Message, int Restarts);

/// <summary>One gateway process: one NDI source, one ring.</summary>
/// <param name="Name">NDI source name.</param>
/// <param name="RingPath">The ring written by the engine.</param>
/// <param name="Adapters">IPv4 addresses of the network cards to bind to (empty = all).</param>
/// <param name="Discovery">Discovery server(s), comma-separated, or null for mDNS.</param>
/// <param name="Groups">NDI groups, comma-separated, or null.</param>
public sealed record NdiGatewaySpec(string Name, string RingPath, IReadOnlyList<string>? Adapters = null, string? Discovery = null, string? Groups = null);

/// <summary>Options of <see cref="NdiGatewayHost"/>.</summary>
public sealed record NdiGatewayHostOptions
{
    /// <summary>Explicit path of the gateway (exe or dll); otherwise see <see cref="BinaryLocator.FindGateway"/>.</summary>
    public string? GatewayPath { get; init; }

    /// <summary>Do not load NDI; the gateway reads the ring and discards frames (tests, machines without NDI).</summary>
    public bool DryRun { get; init; }

    /// <summary>Network cards for every gateway built by <see cref="NdiGatewayHost.FromPlan"/>.</summary>
    public IReadOnlyList<string> Adapters { get; init; } = [];

    /// <summary>Discovery server for every gateway built by <see cref="NdiGatewayHost.FromPlan"/>.</summary>
    public string? Discovery { get; init; }

    /// <summary>NDI groups for every gateway built by <see cref="NdiGatewayHost.FromPlan"/>.</summary>
    public string? Groups { get; init; }

    /// <summary>Delay before a crashed gateway is started again (design: ≤ 1 s).</summary>
    public TimeSpan RestartDelay { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>How often to look for the NDI runtime again after it was missing.</summary>
    public TimeSpan RuntimeMissingRetry { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Receives the gateways' stderr, prefixed with the source name.</summary>
    public Action<string>? Log { get; init; }

    /// <summary>The download page named in the "runtime missing" message.</summary>
    public string RuntimeDownloadHint { get; init; } = "Install the NDI runtime (NDI Tools) from the NDI website, then restart the gateway.";
}

/// <summary>
/// Starts one <c>Pfc.NdiGateway</c> per NDI ring and keeps it running: a crashed gateway is started again within a
/// second; a missing NDI runtime is a clean state with a message, not a failure of the app.
/// </summary>
public sealed class NdiGatewayHost : IAsyncDisposable
{
    private const int ExitRuntimeMissing = 3;
    private readonly NdiGatewayHostOptions _options;
    // Replaced as a whole (never changed in place), so that a status read on another thread sees one set or the other.
    private volatile Runner[] _runners;
    private readonly CancellationTokenSource _cts = new();
    private int _disposed;
    private bool _started;

    /// <summary>Creates a host for the given gateways; nothing runs before <see cref="Start"/>.</summary>
    public NdiGatewayHost(IEnumerable<NdiGatewaySpec> gateways, NdiGatewayHostOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(gateways);
        _options = options ?? new NdiGatewayHostOptions();
        _runners = [.. gateways.Select(spec => new Runner(this, spec))];
    }

    /// <summary>One gateway per NDI output of the plan, with the network settings of the options.</summary>
    public static NdiGatewayHost FromPlan(OutputPlan plan, NdiGatewayHostOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        options ??= new NdiGatewayHostOptions();
        return new NdiGatewayHost(Specs(plan, options), options);
    }

    private static List<NdiGatewaySpec> Specs(OutputPlan plan, NdiGatewayHostOptions options) =>
    [
        .. plan.NdiOutputs.Select(o => (NdiTarget)o.Target)
            .Select(t => new NdiGatewaySpec(t.SourceName, t.RingPath, options.Adapters, options.Discovery, options.Groups)),
    ];

    /// <summary>
    /// Changes the running set to the NDI outputs of <paramref name="plan"/>. A source that stays the same is not touched:
    /// switching the NDI source of the stage off or on must never interrupt the stream. One that gave up is tried again. One call at a time.
    /// </summary>
    public async Task UpdateAsync(OutputPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        Runner[] old = _runners;
        Runner[] next = [.. Specs(plan, _options).Select(spec => old.FirstOrDefault(r => r.Spec == spec && r.Status.State != GatewayState.Failed) ?? new Runner(this, spec))];
        _runners = next;
        // Stopped before the new ones start: a renamed source reads the same ring as the one it replaces.
        await Task.WhenAll(old.Except(next).Select(r => r.StopAsync())).ConfigureAwait(false);
        if (_started && Volatile.Read(ref _disposed) == 0)
        {
            foreach (Runner r in next.Except(old))
            {
                r.Start();
            }
        }
    }

    /// <summary>Status of every gateway (a snapshot).</summary>
    public IReadOnlyList<GatewayStatus> Statuses => _runners.Select(r => r.Status).ToList();

    /// <summary>A gateway changed state. Raised on a background thread.</summary>
    public event Action<GatewayStatus>? StatusChanged;

    /// <summary>Starts all gateways.</summary>
    public void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        foreach (Runner r in _runners)
        {
            r.Start();
        }
    }

    /// <summary>Waits until every gateway is in one of the given states.</summary>
    public async Task WaitForAsync(Func<GatewayStatus, bool> predicate, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check()
        {
            if (Statuses.All(predicate))
            {
                tcs.TrySetResult();
            }
        }

        void Handler(GatewayStatus _) => Check();
        StatusChanged += Handler;
        try
        {
            Check();
            await tcs.Task.WaitAsync(timeout).ConfigureAwait(false);
        }
        finally
        {
            StatusChanged -= Handler;
        }
    }

    /// <summary>Process ids of the running gateways (tests kill one to check the restart).</summary>
    public IReadOnlyList<int> ProcessIds => _runners.Select(r => r.ProcessId).Where(p => p != 0).ToList();

    /// <summary>Stops all gateways (the stdin pipe closes, then kill after a short wait).</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _cts.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(_runners.Select(r => r.StopAsync())).ConfigureAwait(false);
        _cts.Dispose();
    }

    private sealed class Runner
    {
        private readonly NdiGatewayHost _host;
        private readonly NdiGatewaySpec _spec;
        private readonly CancellationTokenSource _stop;
        private readonly object _gate = new();
        private GatewayStatus _status;
        private Process? _process;
        private Task? _loop;

        public Runner(NdiGatewayHost host, NdiGatewaySpec spec)
        {
            _host = host;
            _spec = spec;
            _stop = CancellationTokenSource.CreateLinkedTokenSource(host._cts.Token);
            _status = new GatewayStatus(spec.Name, GatewayState.Stopped, string.Empty, 0);
        }

        public NdiGatewaySpec Spec => _spec;

        public GatewayStatus Status
        {
            get { lock (_gate) { return _status; } }
        }

        public int ProcessId
        {
            get
            {
                lock (_gate)
                {
                    try
                    {
                        return _process is { HasExited: false } p ? p.Id : 0;
                    }
                    catch (InvalidOperationException)
                    {
                        return 0;
                    }
                }
            }
        }

        public void Start() => _loop = Task.Run(RunAsync, CancellationToken.None);

        public async Task StopAsync()
        {
            // First: the loop must not start the process again that is stopped below.
            await _stop.CancelAsync().ConfigureAwait(false);
            Process? p;
            lock (_gate)
            {
                p = _process;
            }

            if (p is not null)
            {
                Terminate(p);
            }

            if (_loop is not null)
            {
                await ((Task)_loop).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            Set(GatewayState.Stopped, string.Empty);
            _stop.Dispose(); // also takes its registration off the token of the host
        }

        private static void Terminate(Process p)
        {
            try
            {
                if (p.HasExited)
                {
                    return;
                }

                try
                {
                    p.StandardInput.Close(); // --exit-on-stdin-eof: a clean stop
                }
                catch (Exception e) when (e is IOException or InvalidOperationException)
                {
                    // Already closed.
                }

                if (!p.WaitForExit(1500))
                {
                    p.Kill(entireProcessTree: true);
                }
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Gone already.
            }
        }

        private async Task RunAsync()
        {
            CancellationToken ct = _stop.Token;
            NdiGatewayHostOptions o = _host._options;
            LaunchTarget? target = BinaryLocator.FindGateway(o.GatewayPath);
            if (target is null)
            {
                Set(GatewayState.Failed, "Pfc.NdiGateway was not found. Set PFC_GATEWAY_BIN or put it next to the app.");
                return;
            }

            int restarts = 0;
            int quickFailures = 0;
            while (!ct.IsCancellationRequested)
            {
                Set(restarts == 0 ? GatewayState.Starting : GatewayState.Restarting, string.Empty);
                var started = Stopwatch.StartNew();
                int exitCode;
                using var process = new Process { StartInfo = target.CreateStartInfo(Arguments(o), redirectStdin: true, redirectStdout: true) };
                try
                {
                    process.OutputDataReceived += (_, e) =>
                    {
                        if (e.Data is { } line && line.StartsWith("PFC-STATUS ", StringComparison.Ordinal))
                        {
                            OnStatusLine(line);
                        }
                    };
                    process.ErrorDataReceived += (_, e) =>
                    {
                        if (e.Data is not null)
                        {
                            o.Log?.Invoke($"[{_spec.Name}] {e.Data}");
                        }
                    };
                    if (!process.Start())
                    {
                        throw new InvalidOperationException("The gateway did not start.");
                    }

                    lock (_gate)
                    {
                        _process = process;
                    }

                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    try
                    {
                        await process.WaitForExitAsync(ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        Terminate(process);
                        return;
                    }

                    process.WaitForExit(); // flush the output handlers
                    exitCode = process.ExitCode;
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    Set(GatewayState.Failed, $"The gateway cannot be started: {e.Message}");
                    return;
                }
                finally
                {
                    lock (_gate)
                    {
                        _process = null;
                    }
                }

                if (exitCode == ExitRuntimeMissing)
                {
                    if (Status.State != GatewayState.RuntimeMissing)
                    {
                        Set(GatewayState.RuntimeMissing, o.RuntimeDownloadHint);
                    }

                    try
                    {
                        await Task.Delay(o.RuntimeMissingRetry, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    continue;
                }

                quickFailures = started.Elapsed < TimeSpan.FromSeconds(3) ? quickFailures + 1 : 0;
                restarts++;
                Set(GatewayState.Restarting, $"The gateway exited with code {exitCode}.");
                TimeSpan delay = quickFailures >= 5 ? TimeSpan.FromSeconds(2) : o.RestartDelay;
                try
                {
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        private IEnumerable<string> Arguments(NdiGatewayHostOptions o)
        {
            yield return "--ring";
            yield return _spec.RingPath;
            yield return "--name";
            yield return _spec.Name;
            foreach (string a in _spec.Adapters ?? [])
            {
                yield return "--adapter";
                yield return a;
            }

            if (!string.IsNullOrWhiteSpace(_spec.Discovery))
            {
                yield return "--discovery";
                yield return _spec.Discovery;
            }

            if (!string.IsNullOrWhiteSpace(_spec.Groups))
            {
                yield return "--groups";
                yield return _spec.Groups;
            }

            yield return "--stats";
            yield return "60";
            yield return "--exit-on-stdin-eof";
            if (o.DryRun)
            {
                yield return "--dry-run";
            }
        }

        private void OnStatusLine(string line)
        {
            // "PFC-STATUS <state> [message]"
            string[] parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            string state = parts.Length > 1 ? parts[1] : string.Empty;
            string message = parts.Length > 2 ? parts[2] : string.Empty;
            switch (state)
            {
                case "running":
                    Set(GatewayState.Running, string.Empty);
                    break;
                case "runtime-missing":
                    Set(GatewayState.RuntimeMissing, string.IsNullOrEmpty(message) ? _host._options.RuntimeDownloadHint : $"{message} {_host._options.RuntimeDownloadHint}");
                    break;
                default:
                    break;
            }

        }

        private void Set(GatewayState state, string message)
        {
            GatewayStatus s;
            lock (_gate)
            {
                int restarts = _status.Restarts;
                if (state == GatewayState.Restarting && _status.State != GatewayState.Restarting)
                {
                    restarts++;
                }

                s = new GatewayStatus(_spec.Name, state, message, restarts);
                if (s == _status)
                {
                    return;
                }

                _status = s;
            }

            try
            {
                _host.StatusChanged?.Invoke(s);
            }
#pragma warning disable CA1031 // A UI handler must not break supervision.
            catch (Exception e)
#pragma warning restore CA1031
            {
                _host._options.Log?.Invoke($"status handler threw: {e.Message}");
            }
        }
    }
}
