// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Pfc.Engine.V1;

namespace Pfc.Engine.Client;

/// <summary>Lifecycle of the engine as the UI shows it.</summary>
public enum SupervisorState
{
    /// <summary>Not started, or disposed.</summary>
    Stopped,

    /// <summary>The first engine is starting.</summary>
    Starting,

    /// <summary>The engine runs and is configured.</summary>
    Running,

    /// <summary>The engine exited unexpectedly; a new one is being started.</summary>
    Restarting,

    /// <summary>Too many restarts, or the engine cannot be started at all. <see cref="EngineSupervisor.FailureMessage"/> says why. The supervisor keeps trying, slowly (<see cref="EngineSupervisorOptions.SlowRetryInterval"/>), and <see cref="EngineSupervisor.RestartNow"/> tries at once.</summary>
    Failed,
}

/// <summary>Last known state of one output, for the status bar.</summary>
public sealed record OutputStatusInfo(string OutputId, OutputState State, ulong FramesSent, ulong FramesDropped, uint Receivers, string Message);

/// <summary>Timing of one automatic restart.</summary>
/// <param name="ToReady">From the supervisor noticing the exit → new engine reported Ready.</param>
/// <param name="ToSceneApplied">Exit → the re-sent scene was applied (equals <see cref="ToReady"/> when there was no scene yet).</param>
public sealed record RestartInfo(int Number, int ExitCode, TimeSpan ToReady, TimeSpan ToSceneApplied);

/// <summary>Options of the supervisor.</summary>
public sealed record EngineSupervisorOptions
{
    /// <summary>Options of every <see cref="EngineClient"/> it starts.</summary>
    public EngineClientOptions Client { get; init; } = new();

    /// <summary>Delay before restart number n (1-based, within the window); the last entry repeats. The first restart is immediate (norm L15: picture back within 2 s).</summary>
    public IReadOnlyList<TimeSpan> RestartDelays { get; init; } = [TimeSpan.Zero, TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)];

    /// <summary>More restarts than this within <see cref="RestartWindow"/> put the supervisor in <see cref="SupervisorState.Failed"/>.</summary>
    public int MaxRestartsInWindow { get; init; } = 6;

    /// <summary>The window of <see cref="MaxRestartsInWindow"/>.</summary>
    public TimeSpan RestartWindow { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>How often a ping is sent to the running engine (the watchdog).</summary>
    public TimeSpan PingInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>No <c>Pong</c> for longer than this while Running: the engine is hung; it is killed and restarted (counts as a restart). Not applied before Ready (start-up).</summary>
    public TimeSpan HangTimeout { get; init; } = TimeSpan.FromMilliseconds(2500);

    /// <summary>While <see cref="SupervisorState.Failed"/> the supervisor tries again after this time, and again and again (the restart budget is not reset, so each try is a single attempt until the window has passed).</summary>
    public TimeSpan SlowRetryInterval { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Transition used when the last scene is re-sent after a restart.</summary>
    public Transition ResendTransition { get; init; } = new() { Kind = Transition.Types.Kind.Cut };
}

/// <summary>
/// Design deviation D-2: the supervisor of the engine lives in C# for v0.1. It keeps the desired configuration and the
/// last scene; when the engine exits unexpectedly it starts a new one (with back-off and a maximum restart rate) and
/// sends Configure and the last scene again, so the picture is back quickly. The NDI gateways keep repeating the last
/// frame meanwhile (see <c>schema/shm/v1.md</c> §5).
/// </summary>
public sealed class EngineSupervisor : ISceneSink, IAsyncDisposable
{
    private readonly EngineSupervisorOptions _options;
    private readonly object _gate = new();
    private readonly Dictionary<string, OutputStatusInfo> _outputs = [];
    private readonly List<DateTime> _restartTimes = [];
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource _firstSettled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IReadOnlyList<OutputDefinition> _desired = [];
    private IReadOnlyList<string> _fontDirs = [];
    private EngineClient? _client;
    private Task? _loop;
    private Scene? _lastScene;
    private Transition? _lastTransition;
    private long _sceneIds;
    private long _resendSceneId;
    private long _resendStartedAt;
    private TimeSpan _resendToReady;
    private int _restartNumber;
    private int _exitCode;
    private SupervisorState _state = SupervisorState.Stopped;
    private string _failure = string.Empty;
    private TaskCompletionSource? _manualRestart;
    private volatile bool _userRestart;
    private Monitors? _monitors;
    private int _disposed;

    /// <summary>Creates a supervisor; nothing starts before <see cref="StartAsync"/>.</summary>
    public EngineSupervisor(EngineSupervisorOptions? options = null) => _options = options ?? new EngineSupervisorOptions();

    /// <summary>Current lifecycle state.</summary>
    public SupervisorState State
    {
        get { lock (_gate) { return _state; } }
    }

    /// <summary>Why the supervisor is <see cref="SupervisorState.Failed"/>; empty otherwise.</summary>
    public string FailureMessage
    {
        get { lock (_gate) { return _failure; } }
    }

    /// <summary>Number of automatic restarts so far.</summary>
    public int Restarts
    {
        get { lock (_gate) { return _restartNumber; } }
    }

    /// <summary>The engine version string, once it ran.</summary>
    public string? EngineVersion { get; private set; }

    /// <summary>Status of every configured output (a snapshot).</summary>
    public IReadOnlyList<OutputStatusInfo> Outputs
    {
        get
        {
            lock (_gate)
            {
                return _outputs.Values.OrderBy(o => o.OutputId, StringComparer.Ordinal).ToList();
            }
        }
    }

    /// <summary>The lifecycle state changed.</summary>
    public event Action<SupervisorState>? StateChanged;

    /// <summary>An output changed state or reported statistics (about once per second per output).</summary>
    public event Action<OutputStatusInfo>? OutputStatusChanged;

    /// <summary>A scene was applied by all running outputs (ids are those returned by <see cref="SetScene(Scene, Transition)"/>).</summary>
    public event Action<SceneApplied>? SceneApplied;

    /// <summary>The engine reported an error (bad image path, bad configuration ...).</summary>
    public event Action<Engine.V1.Error>? EngineError;

    /// <summary>The engine reported the monitors it sees (after every start, and on <see cref="RequestMonitors"/>).</summary>
    public event Action<Monitors>? MonitorsChanged;

    /// <summary>The monitors the engine reported last, or null when it never ran.</summary>
    public Monitors? Monitors
    {
        get { lock (_gate) { return _monitors; } }
    }

    /// <summary>Asks the running engine for its monitor list again (<see cref="MonitorsChanged"/> follows).</summary>
    public void RequestMonitors()
    {
        EngineClient? client;
        lock (_gate)
        {
            client = _client;
        }

        client?.RequestMonitors();
    }

    /// <summary>An automatic restart finished (the engine is up and showed the last scene again).</summary>
    public event Action<RestartInfo>? Restarted;

    /// <summary>Sets the outputs (and font folders) the engine should run; forwards them to a running engine.</summary>
    public Task ConfigureAsync(IEnumerable<OutputDefinition> outputs, IEnumerable<string>? fontDirs = null)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        var list = outputs.ToList();
        var fonts = fontDirs?.ToList() ?? [];
        lock (_gate)
        {
            _desired = list;
            _fontDirs = fonts;
            foreach (string stale in _outputs.Keys.Except(list.Select(o => o.Id)).ToList())
            {
                _outputs.Remove(stale);
            }

            foreach (OutputDefinition o in list)
            {
                _outputs.TryAdd(o.Id, new OutputStatusInfo(o.Id, OutputState.Starting, 0, 0, 0, string.Empty));
            }

            return _client?.ConfigureAsync(list, fonts) ?? Task.CompletedTask;
        }
    }

    /// <summary>Starts the engine and keeps it running. Completes when it runs, or when it could not be started.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_loop is not null)
            {
                throw new InvalidOperationException("The supervisor was started already.");
            }

            _loop = Task.Run(RunAsync, CancellationToken.None);
        }

        await _firstSettled.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Waits until the state is <paramref name="wanted"/>.</summary>
    public async Task WaitForStateAsync(SupervisorState wanted, TimeSpan timeout)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(SupervisorState s)
        {
            if (s == wanted)
            {
                tcs.TrySetResult();
            }
        }

        StateChanged += Handler;
        try
        {
            if (State == wanted)
            {
                return;
            }

            await tcs.Task.WaitAsync(timeout).ConfigureAwait(false);
        }
        finally
        {
            StateChanged -= Handler;
        }
    }

    /// <summary>
    /// Starts a new engine at once: after <see cref="SupervisorState.Failed"/> it ends the wait, and while the engine runs
    /// it replaces it (the "Restart engine" action). The restart budget is reset; a requested restart does not count as a
    /// crash. The outputs, the font folders and the last scene are sent to the new engine.
    /// </summary>
    public void RestartNow()
    {
        EngineClient? kill = null;
        lock (_gate)
        {
            _restartTimes.Clear();
            if (_manualRestart is { } manual)
            {
                manual.TrySetResult();
            }
            else if (_client is { } running)
            {
                _userRestart = true;
                kill = running;
            }
        }

        kill?.Kill();
    }

    /// <summary>Shows a scene on all outputs and remembers it for restarts; returns its id. Never blocks.</summary>
    public ulong SetScene(Scene scene, Transition transition)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(transition);
        ulong id = (ulong)Interlocked.Increment(ref _sceneIds);
        lock (_gate)
        {
            _lastScene = scene;
            _lastTransition = transition;
            _client?.SetScene(scene, transition, id);
        }

        return id;
    }

    /// <inheritdoc />
    void ISceneSink.SetScene(Scene scene, Transition transition) => SetScene(scene, transition);

    /// <inheritdoc />
    public void Prewarm(IReadOnlyList<Scene> scenes)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        EngineClient? client;
        lock (_gate)
        {
            client = _client;
        }

        client?.Prewarm(scenes);
    }

    /// <summary>Asks the running engine for a round trip (health check).</summary>
    public Task<TimeSpan> PingAsync(CancellationToken cancellationToken = default)
    {
        EngineClient? client;
        lock (_gate)
        {
            client = _client;
        }

        return client is null ? Task.FromException<TimeSpan>(new InvalidOperationException("The engine is not running.")) : client.PingAsync(cancellationToken);
    }

    /// <summary>The process id of the running engine, or null (tests kill it to check the restart).</summary>
    public int? EngineProcessId
    {
        get { lock (_gate) { return _client?.ProcessId; } }
    }

    /// <summary>Stops the engine (Shutdown, then kill) and the supervision.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _cts.CancelAsync().ConfigureAwait(false);
        EngineClient? client;
        Task? loop;
        lock (_gate)
        {
            client = _client;
            loop = _loop;
            _manualRestart?.TrySetResult();
        }

        if (client is not null)
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }

        if (loop is not null)
        {
            await ((Task)loop).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        SetState(SupervisorState.Stopped, string.Empty);
        _cts.Dispose();
    }

    // ---------------------------------------------------------------------------------------------

    private async Task RunAsync()
    {
        CancellationToken ct = _cts.Token;
        bool first = true;
        int failedStarts = 0;
        while (!ct.IsCancellationRequested)
        {
            SetState(first ? SupervisorState.Starting : SupervisorState.Restarting, string.Empty);
            EngineClient client;
            try
            {
                client = await EngineClient.StartAsync(_options.Client, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (EngineStartException e)
            {
                failedStarts++;
                _options.Client.Log?.Invoke($"engine start failed ({failedStarts}): {e.Message}");
                if (e.Message.Contains("was not found", StringComparison.Ordinal) || !await BackOffAsync(failedStarts, e.Message, ct).ConfigureAwait(false))
                {
                    await FailAsync(e.Message, ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested)
                    {
                        break;
                    }

                    failedStarts = 0;
                }

                first = false;
                continue;
            }

            failedStarts = 0;
            long exitTimestamp = Volatile.Read(ref _lastExitTimestamp);
            client.SceneApplied += OnSceneApplied;
            client.OutputStatusChanged += OnOutputStatus;
            client.Error += e => EngineError?.Invoke(e);
            client.MonitorsReported += OnMonitors;
            EngineVersion = client.Info?.EngineVersion;
            TimeSpan toReady = exitTimestamp == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(exitTimestamp);
            lock (_gate)
            {
                _client = client;
                _resendToReady = toReady;
                _resendStartedAt = exitTimestamp;
                _ = client.ConfigureAsync(_desired, _fontDirs);
                if (_lastScene is { } scene)
                {
                    _resendSceneId = (long)(ulong)Interlocked.Increment(ref _sceneIds);
                    client.SetScene(scene, _options.ResendTransition, (ulong)_resendSceneId);
                }
                else
                {
                    _resendSceneId = 0;
                }
            }

            SetState(SupervisorState.Running, string.Empty);
            if (client.LastMonitors is { } early)
            {
                OnMonitors(early);
            }

            _ = Task.Run(() => WatchdogAsync(client, ct), CancellationToken.None);
            if (exitTimestamp != 0 && _resendSceneId == 0)
            {
                RaiseRestarted(toReady, toReady);
            }

            _firstSettled.TrySetResult();
            first = false;

            int code = await client.Exited.ConfigureAwait(false);
            Volatile.Write(ref _lastExitTimestamp, Stopwatch.GetTimestamp());
            lock (_gate)
            {
                _client = null;
                _exitCode = code;
                foreach (string id in _outputs.Keys.ToList())
                {
                    _outputs[id] = _outputs[id] with { State = OutputState.Stopped, Message = "engine restarting" };
                }
            }

            foreach (OutputStatusInfo o in Outputs)
            {
                OutputStatusChanged?.Invoke(o);
            }

            await client.DisposeAsync().ConfigureAwait(false);
            if (ct.IsCancellationRequested)
            {
                break;
            }

            bool requested = _userRestart;
            _userRestart = false;
            _options.Client.Log?.Invoke(requested ? "pfc-engine is restarted at the operator's request" : $"pfc-engine exited with code {code}; restarting");
            TimeSpan delay = TimeSpan.Zero;
            if (!requested)
            {
                lock (_gate)
                {
                    DateTime now = DateTime.UtcNow;
                    _restartTimes.RemoveAll(t => now - t > _options.RestartWindow);
                    _restartTimes.Add(now);
                    _restartNumber++;
                    int n = _restartTimes.Count;
                    delay = n > _options.MaxRestartsInWindow ? Timeout.InfiniteTimeSpan : DelayFor(n);
                }
            }

            if (delay == Timeout.InfiniteTimeSpan)
            {
                await FailAsync($"pfc-engine keeps exiting (last exit code {code}).", ct).ConfigureAwait(false);
                continue;
            }

            SetState(SupervisorState.Restarting, string.Empty);
            if (delay > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        _firstSettled.TrySetResult();
    }

    private long _lastExitTimestamp;

    private TimeSpan DelayFor(int n)
    {
        IReadOnlyList<TimeSpan> d = _options.RestartDelays;
        return d.Count == 0 ? TimeSpan.Zero : d[Math.Min(n, d.Count) - 1];
    }

    private async Task<bool> BackOffAsync(int failures, string message, CancellationToken ct)
    {
        if (failures > _options.MaxRestartsInWindow)
        {
            return false;
        }

        _ = message;
        try
        {
            await Task.Delay(DelayFor(failures) + TimeSpan.FromMilliseconds(100), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return true;
        }

        return true;
    }

    /// <summary>One ping per interval; no Pong for too long while the engine is Running means it hangs: kill it, the normal exit path restarts it.</summary>
    private async Task WatchdogAsync(EngineClient client, CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(_options.PingInterval);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (client.Exited.IsCompleted)
                {
                    return;
                }

                TimeSpan silent = client.SinceLastPong;
                if (silent > _options.HangTimeout)
                {
                    _options.Client.Log?.Invoke($"pfc-engine does not answer (no Pong for {silent.TotalSeconds:0.0} s); killing it to restart");
                    client.Kill();
                    return;
                }

                client.SendPing();
            }
        }
        catch (OperationCanceledException)
        {
            // Disposing.
        }
    }

    private void OnMonitors(Monitors monitors)
    {
        lock (_gate)
        {
            _monitors = monitors;
        }

        MonitorsChanged?.Invoke(monitors);
    }

    private async Task FailAsync(string message, CancellationToken ct)
    {
        TaskCompletionSource manual = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _manualRestart = manual;
        }

        SetState(SupervisorState.Failed, message);
        _firstSettled.TrySetResult();
        try
        {
            // Not for ever: the cause may be gone (a hung driver, a missing file that was put back).
            await manual.Task.WaitAsync(_options.SlowRetryInterval, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Disposing.
        }
        catch (TimeoutException)
        {
            _options.Client.Log?.Invoke("trying to start pfc-engine again");
        }
        finally
        {
            lock (_gate)
            {
                _manualRestart = null;
            }
        }
    }

    private void SetState(SupervisorState state, string failure)
    {
        lock (_gate)
        {
            if (_state == state && _failure == failure)
            {
                return;
            }

            _state = state;
            _failure = failure;
        }

        StateChanged?.Invoke(state);
    }

    private void OnSceneApplied(SceneApplied applied)
    {
        long resend = Interlocked.Read(ref _resendSceneId);
        if (resend != 0 && applied.SceneId == (ulong)resend)
        {
            Interlocked.Exchange(ref _resendSceneId, 0);
            TimeSpan total = Stopwatch.GetElapsedTime(_resendStartedAt);
            RaiseRestarted(_resendToReady, total);
        }

        SceneApplied?.Invoke(applied);
    }

    private void RaiseRestarted(TimeSpan toReady, TimeSpan toApplied)
    {
        int number;
        int code;
        lock (_gate)
        {
            number = _restartNumber;
            code = _exitCode;
        }

        Restarted?.Invoke(new RestartInfo(number, code, toReady, toApplied));
    }

    private void OnOutputStatus(OutputStatus s)
    {
        var info = new OutputStatusInfo(s.OutputId, s.State, s.FramesSent, s.FramesDropped, s.Receivers, s.Message);
        lock (_gate)
        {
            _outputs[s.OutputId] = info;
        }

        OutputStatusChanged?.Invoke(info);
    }
}
