// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Concurrent;
using System.Diagnostics;
using Google.Protobuf;
using Pfc.Engine.V1;

namespace Pfc.Engine.Client;

/// <summary>Something that can show scenes: an <see cref="EngineClient"/>, an <see cref="EngineSupervisor"/>, or a test fake.</summary>
public interface ISceneSink
{
    /// <summary>Shows a scene. Must return immediately (no I/O on the caller's thread).</summary>
    void SetScene(Scene scene, Transition transition);

    /// <summary>Hints scenes that are likely to be shown next; must return immediately.</summary>
    void Prewarm(IReadOnlyList<Scene> scenes);
}

/// <summary>Options of <see cref="EngineClient.StartAsync"/>.</summary>
public sealed record EngineClientOptions
{
    /// <summary>Explicit path of the engine; otherwise see <see cref="BinaryLocator.FindEngine"/>.</summary>
    public string? EnginePath { get; init; }

    /// <summary>Receives the engine's stderr, line by line, and the client's own diagnostics.</summary>
    public Action<string>? Log { get; init; }

    /// <summary>How long to wait for <c>Ready</c>.</summary>
    public TimeSpan ReadyTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Extra environment variables for the engine process.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }
}

/// <summary>The engine reported another protocol version or could not be started.</summary>
public sealed class EngineStartException : Exception
{
    /// <summary>Creates the exception.</summary>
    public EngineStartException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>
/// One running <c>pfc-engine run</c> process: frames on stdin/stdout (engine/v1), stderr to a log callback. All sends
/// go through a single writer thread; <see cref="SetScene"/> and <see cref="Prewarm"/> never block the caller, and when
/// scenes arrive faster than they can be written only the newest is sent.
/// </summary>
public sealed class EngineClient : ISceneSink, IAsyncDisposable
{
    private readonly Process _process;
    private readonly Action<string>? _log;
    private readonly object _gate = new();
    private readonly LinkedList<Pending> _queue = new();
    private readonly Thread _writer;
    private readonly Thread _reader;
    private ChildLines? _stderr;
    private readonly ConcurrentDictionary<ulong, TaskCompletionSource<DateTime>> _pings = new();
    private readonly TaskCompletionSource<Ready> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _sceneIds;
    private long _nonce;
    private long _scenesSent;
    private long _scenesSkipped;
    private long _lastPong = Stopwatch.GetTimestamp();
    private bool _closing;
    private int _disposed;

    private sealed record Pending(ToEngine Message, TaskCompletionSource? Written);

    private EngineClient(Process process, Action<string>? log)
    {
        _process = process;
        _log = log;
        _writer = new Thread(WriterLoop) { IsBackground = true, Name = "engine-writer" };
        _reader = new Thread(ReaderLoop) { IsBackground = true, Name = "engine-reader" };
    }

    /// <summary>The engine's first message.</summary>
    public Ready? Info { get; private set; }

    /// <summary>The process id of the engine.</summary>
    public int ProcessId => _process.Id;

    /// <summary>Completes with the exit code when the engine process ended (also after <see cref="ShutdownAsync"/>).</summary>
    public Task<int> Exited => _exited.Task;

    /// <summary>Number of scenes written to the engine.</summary>
    public long ScenesSent => Interlocked.Read(ref _scenesSent);

    /// <summary>Number of scenes that were replaced by a newer one before they were written.</summary>
    public long ScenesSkipped => Interlocked.Read(ref _scenesSkipped);

    /// <summary>A scene was applied by all running outputs. Raised on the reader thread; keep handlers fast.</summary>
    public event Action<SceneApplied>? SceneApplied;

    /// <summary>An output changed state or reported its statistics (about once per second). Raised on the reader thread.</summary>
    public event Action<OutputStatus>? OutputStatusChanged;

    /// <summary>The engine reported its monitors (after Ready, and on request). Raised on the reader thread.</summary>
    public event Action<Monitors>? MonitorsReported;

    /// <summary>The engine reported an error. Raised on the reader thread.</summary>
    public event Action<Engine.V1.Error>? Error;

    /// <summary>The process ended; carries the exit code. Raised once.</summary>
    public event Action<int>? ProcessExited;

    /// <summary>Starts the engine and waits for <c>Ready</c>.</summary>
    /// <exception cref="EngineStartException">The binary was not found, did not start, or speaks another protocol version.</exception>
    public static async Task<EngineClient> StartAsync(EngineClientOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new EngineClientOptions();
        LaunchTarget target = BinaryLocator.FindEngine(options.EnginePath)
            ?? throw new EngineStartException("pfc-engine was not found. Set PFC_ENGINE_BIN, put it next to the app, or build it with 'cargo build --release -p pfc-engine' in src/native.");
        ProcessStartInfo psi = target.CreateStartInfo(["run"]);
        if (options.Environment is not null)
        {
            foreach ((string k, string v) in options.Environment)
            {
                psi.Environment[k] = v;
            }
        }

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var client = new EngineClient(process, options.Log);
        process.Exited += (_, _) => client.OnProcessExited();
        try
        {
            if (!process.Start())
            {
                throw new EngineStartException("pfc-engine did not start.");
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            process.Dispose();
            throw new EngineStartException($"pfc-engine could not be started: {e.Message}", e);
        }

        client._stderr = ChildLines.Start(process.StandardError, "engine-log", line => client._log?.Invoke(line));
        client._reader.Start();
        client._writer.Start();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(options.ReadyTimeout);
            Task winner = await Task.WhenAny(client._ready.Task, client._exited.Task, Task.Delay(Timeout.Infinite, timeout.Token)).ConfigureAwait(false);
            // Not "winner": when the thread pool is busy, the timeout can overtake a Ready that came long before it.
            if (!client._ready.Task.IsCompletedSuccessfully)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new EngineStartException(winner == client._exited.Task
                    ? $"pfc-engine exited with code {client._exited.Task.Result} before it was ready."
                    : "pfc-engine did not report Ready in time.");
            }

            Ready ready = await client._ready.Task.ConfigureAwait(false);
            if (ready.ProtocolVersion != 1)
            {
                throw new EngineStartException($"pfc-engine speaks engine protocol {ready.ProtocolVersion}; this app needs 1.");
            }

            client.Info = ready;
            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Replaces the output set. Completes when the message was written to the engine.</summary>
    public Task ConfigureAsync(IEnumerable<OutputDefinition> outputs, IEnumerable<string>? fontDirs = null)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        var configure = new Configure();
        configure.Outputs.AddRange(outputs.Select(o => o.ToProto()));
        if (fontDirs is not null)
        {
            configure.FontDirs.AddRange(fontDirs);
        }

        return Enqueue(new ToEngine { Configure = configure }, tracked: true);
    }

    /// <inheritdoc />
    void ISceneSink.SetScene(Scene scene, Transition transition) => SetScene(scene, transition);

    /// <summary>Shows a scene; returns its id (echoed in <see cref="SceneApplied"/>). Never blocks.</summary>
    public ulong SetScene(Scene scene, Transition transition) =>
        SetScene(scene, transition, (ulong)Interlocked.Increment(ref _sceneIds));

    /// <summary>Shows a scene with a caller-chosen id (the supervisor keeps its ids unique across engine restarts).</summary>
    internal ulong SetScene(Scene scene, Transition transition, ulong id)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(transition);
        _ = EnqueueLatest(new ToEngine { SetScene = new SetScene { SceneId = id, Transition = transition, Scene = scene } }, ToEngine.MsgOneofCase.SetScene);
        return id;
    }

    /// <inheritdoc />
    public void Prewarm(IReadOnlyList<Scene> scenes)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        var p = new Prewarm();
        p.Scenes.AddRange(scenes);
        _ = EnqueueLatest(new ToEngine { Prewarm = p }, ToEngine.MsgOneofCase.Prewarm);
    }

    /// <summary>The monitors the engine reported last, or null before the first report.</summary>
    public Monitors? LastMonitors { get; private set; }

    /// <summary>Time since the engine last answered a ping (or since it reported Ready).</summary>
    public TimeSpan SinceLastPong => Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastPong));

    /// <summary>Sends a ping without waiting for the answer (the supervisor's watchdog looks at <see cref="SinceLastPong"/>).</summary>
    public void SendPing() =>
        _ = Enqueue(new ToEngine { Ping = new Ping { Nonce = (ulong)Interlocked.Increment(ref _nonce) } }, tracked: false);

    /// <summary>Asks the engine for a fresh <see cref="MonitorsReported"/>.</summary>
    public void RequestMonitors() => _ = Enqueue(new ToEngine { ListMonitors = new ListMonitors() }, tracked: false);

    /// <summary>Round trip to the engine; returns the time it took.</summary>
    public async Task<TimeSpan> PingAsync(CancellationToken cancellationToken = default)
    {
        ulong nonce = (ulong)Interlocked.Increment(ref _nonce);
        var tcs = new TaskCompletionSource<DateTime>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pings[nonce] = tcs;
        long start = Stopwatch.GetTimestamp();
        try
        {
            await Enqueue(new ToEngine { Ping = new Ping { Nonce = nonce } }, tracked: false).ConfigureAwait(false);
            await tcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return Stopwatch.GetElapsedTime(start);
        }
        finally
        {
            _pings.TryRemove(nonce, out _);
        }
    }

    /// <summary>Asks the engine to stop and waits up to <paramref name="timeout"/>; kills it after that.</summary>
    public async Task ShutdownAsync(TimeSpan timeout)
    {
        lock (_gate)
        {
            if (_closing)
            {
                goto wait;
            }

            _closing = true;
            _queue.AddLast(new Pending(new ToEngine { Shutdown = new Shutdown() }, null));
            Monitor.PulseAll(_gate);
        }

    wait:
        Task done = _exited.Task;
        await ((Task)done).WaitAsync(timeout).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (!done.IsCompleted)
        {
            Kill();
            await ((Task)done).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>Kills the engine process at once (tests, last resort).</summary>
    public void Kill()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await ShutdownAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                _closing = true;
                Monitor.PulseAll(_gate);
            }

            _stderr?.Finish();
            _process.Dispose();
        }
    }

    // ---------------------------------------------------------------------------------------------

    private Task Enqueue(ToEngine message, bool tracked)
    {
        TaskCompletionSource? written = tracked || message.MsgCase == ToEngine.MsgOneofCase.Ping
            ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
            : null;
        lock (_gate)
        {
            if (_closing)
            {
                written?.TrySetException(new ObjectDisposedException(nameof(EngineClient)));
                return written?.Task ?? Task.CompletedTask;
            }

            _queue.AddLast(new Pending(message, written));
            Monitor.PulseAll(_gate);
        }

        return written?.Task ?? Task.CompletedTask;
    }

    /// <summary>Appends a message after removing an older unwritten message of the same kind (newest wins).</summary>
    private Task EnqueueLatest(ToEngine message, ToEngine.MsgOneofCase kind)
    {
        lock (_gate)
        {
            if (_closing)
            {
                return Task.CompletedTask;
            }

            for (LinkedListNode<Pending>? n = _queue.First; n is not null;)
            {
                LinkedListNode<Pending>? next = n.Next;
                if (n.Value.Message.MsgCase == kind)
                {
                    _queue.Remove(n);
                    if (kind == ToEngine.MsgOneofCase.SetScene)
                    {
                        Interlocked.Increment(ref _scenesSkipped);
                    }
                }

                n = next;
            }

            _queue.AddLast(new Pending(message, null));
            Monitor.PulseAll(_gate);
        }

        return Task.CompletedTask;
    }

    private void WriterLoop()
    {
        Stream stdin = _process.StandardInput.BaseStream;
        while (true)
        {
            Pending item;
            lock (_gate)
            {
                while (_queue.Count == 0)
                {
                    if (_closing)
                    {
                        goto closed;
                    }

                    Monitor.Wait(_gate);
                }

                item = _queue.First!.Value;
                _queue.RemoveFirst();
            }

            try
            {
                Frames.Write(stdin, item.Message);
                if (item.Message.MsgCase == ToEngine.MsgOneofCase.SetScene)
                {
                    Interlocked.Increment(ref _scenesSent);
                }

                item.Written?.TrySetResult();
                if (item.Message.MsgCase == ToEngine.MsgOneofCase.Shutdown)
                {
                    goto closed;
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // The engine is gone; the exit handler reports it.
                item.Written?.TrySetException(e);
                FailPending(e);
                return;
            }
        }

    closed:
        try
        {
            stdin.Close();
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // Ignore: closing a broken pipe.
        }
    }

    private void FailPending(Exception e)
    {
        lock (_gate)
        {
            foreach (Pending p in _queue)
            {
                p.Written?.TrySetException(e);
            }

            _queue.Clear();
            _closing = true;
        }
    }

    private void ReaderLoop()
    {
        Stream stdout = _process.StandardOutput.BaseStream;
        try
        {
            while (Frames.Read(stdout, FromEngine.Parser) is { } m)
            {
                Dispatch(m);
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ObjectDisposedException or InvalidProtocolBufferException)
        {
            _log?.Invoke($"pfc-engine output stream ended: {e.Message}");
        }
    }

    private void Dispatch(FromEngine m)
    {
        try
        {
            switch (m.MsgCase)
            {
                case FromEngine.MsgOneofCase.Ready:
                    Interlocked.Exchange(ref _lastPong, Stopwatch.GetTimestamp());
                    _ready.TrySetResult(m.Ready);
                    break;
                case FromEngine.MsgOneofCase.Monitors:
                    LastMonitors = m.Monitors;
                    MonitorsReported?.Invoke(m.Monitors);
                    break;
                case FromEngine.MsgOneofCase.SceneApplied:
                    SceneApplied?.Invoke(m.SceneApplied);
                    break;
                case FromEngine.MsgOneofCase.OutputStatus:
                    OutputStatusChanged?.Invoke(m.OutputStatus);
                    break;
                case FromEngine.MsgOneofCase.Error:
                    Error?.Invoke(m.Error);
                    break;
                case FromEngine.MsgOneofCase.Pong:
                    Interlocked.Exchange(ref _lastPong, Stopwatch.GetTimestamp());
                    if (_pings.TryGetValue(m.Pong.Nonce, out TaskCompletionSource<DateTime>? tcs))
                    {
                        tcs.TrySetResult(DateTime.UtcNow);
                    }

                    break;
                default:
                    break;
            }
        }
#pragma warning disable CA1031 // A handler must never kill the reader thread.
        catch (Exception e)
#pragma warning restore CA1031
        {
            _log?.Invoke($"handler for {m.MsgCase} threw: {e.Message}");
        }
    }

    private void OnProcessExited()
    {
        // The reader may still hold unread output; the exit code is what matters here.
        int code;
        try
        {
            _process.WaitForExit();
            code = _process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            code = -1;
        }

        if (_exited.TrySetResult(code))
        {
            lock (_gate)
            {
                _closing = true;
                Monitor.PulseAll(_gate);
            }

            try
            {
                ProcessExited?.Invoke(code);
            }
#pragma warning disable CA1031
            catch (Exception e)
#pragma warning restore CA1031
            {
                _log?.Invoke($"Exited handler threw: {e.Message}");
            }
        }
    }
}
