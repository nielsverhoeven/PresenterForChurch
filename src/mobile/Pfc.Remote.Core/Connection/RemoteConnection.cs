// SPDX-License-Identifier: GPL-3.0-only
using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Pfc.Contracts;

namespace Pfc.Remote.Core;

/// <summary>
/// The WSS client: connects with the pinned certificate, performs hello/welcome, keeps <see cref="State"/> in sync through
/// snapshots and ordered events, measures latency, reconnects by itself, and sends commands.
/// </summary>
/// <remarks>
/// <para><b>Commands are never replayed.</b> A command is sent once. If the connection breaks before its <c>result</c>
/// arrives, the caller gets <see cref="CommandResultKind.ConnectionLost"/>; after reconnecting the app starts from a fresh
/// snapshot and the user decides what to tap next (design 04). The server additionally de-duplicates by request id.</para>
/// <para><b>Threading.</b> One run loop task owns the socket lifecycle; sends are serialised by a semaphore; state changes are
/// published in order from one notifier task, never under a lock. All members are thread-safe.</para>
/// </remarks>
public sealed class RemoteConnection : IAsyncDisposable
{
    private static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;

    private readonly PairedServer _server;
    private readonly RemoteConnectionOptions _options;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly SemaphoreSlim _navLock = new(1, 1);
    private readonly List<(long Seq, TaskCompletionSource Done)> _seqWaiters = [];
    private readonly Dictionary<string, Pending> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _pings = new(StringComparer.Ordinal);
    private readonly Channel<RemoteState> _notifications = Channel.CreateUnbounded<RemoteState>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Channel<bool> _kick = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly string _idPrefix = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _notifier;
    private RemoteState _state = RemoteState.Initial;
    private Task? _runTask;
    private ClientWebSocket? _socket;
    private CancellationTokenSource? _sessionCts;
    private long _counter;
    private long _lastOkSeq;
    private int _disposed;

    private sealed class Pending(TaskCompletionSource<ResultMessage?> completion, long startedAt)
    {
        public TaskCompletionSource<ResultMessage?> Completion { get; } = completion;
        public long StartedAt { get; } = startedAt;
    }

    private enum EndKind { Dropped, Revoked, Unauthorized, Unsupported, CertificateRejected, Stopped }

    private readonly record struct SessionEnd(EndKind Kind, bool WasSynced);

    /// <summary>Creates a connection to <paramref name="server"/>. Nothing happens until <see cref="Start"/>.</summary>
    public RemoteConnection(PairedServer server, RemoteConnectionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(server);
        _server = server;
        _options = options ?? new RemoteConnectionOptions();
        _notifier = Task.Run(NotifyLoopAsync);
    }

    /// <summary>The current state.</summary>
    public RemoteState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>Raised, in order and never under a lock, after every state change. Runs on a pool thread: marshal to the UI thread yourself.</summary>
    public event Action<RemoteState>? StateChanged;

    /// <summary>Raised once when the server explicitly revoked this device (<c>bye revoked</c>). The owner should delete the stored pairing. An unknown token is not this: it ends in <see cref="ConnectionStatus.Unauthorized"/> and the user decides.</summary>
    public event Action? Revoked;

    /// <summary>The server this connection talks to.</summary>
    public PairedServer Server => _server;

    // ------------------------------------------------------------------ lifecycle

    /// <summary>Starts connecting (and reconnecting). Idempotent.</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        lock (_gate)
        {
            if (_runTask is not null)
            {
                return;
            }

            _runTask = Task.Run(() => RunAsync(_lifetime.Token));
        }
    }

    /// <summary>
    /// Drops the current socket and reconnects at once, skipping any backoff. Call it when the app returns to the foreground
    /// or the network changed: the new connection starts with a fresh snapshot. Also the way out of
    /// <see cref="ConnectionStatus.CertificateRejected"/>.
    /// </summary>
    public void ReconnectNow()
    {
        CancellationTokenSource? session;
        lock (_gate)
        {
            session = _sessionCts;
        }

        _kick.Writer.TryWrite(true);
        try
        {
            session?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _lifetime.CancelAsync().ConfigureAwait(false);
        Task? run;
        lock (_gate)
        {
            run = _runTask;
        }

        if (run is not null)
        {
            try
            {
                await run.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        FailAllPending();
        _notifications.Writer.TryComplete();
        await _notifier.ConfigureAwait(false);
        _lifetime.Dispose();
        _sendLock.Dispose();
        _navLock.Dispose();
    }

    // ------------------------------------------------------------------ commands

    /// <summary>A fresh, unique request id.</summary>
    public string NewRequestId() => string.Create(CultureInfo.InvariantCulture, $"{_idPrefix}-{Interlocked.Increment(ref _counter)}");

    /// <summary>Next slide; carries the sequence number the UI was drawn from. Slide navigation is serialised, see <see cref="NavigateAsync"/>.</summary>
    public Task<CommandOutcome> NextAsync(CancellationToken cancellationToken = default) => NavigateAsync(forward: true, cancellationToken);

    /// <summary>Previous slide; carries the sequence number the UI was drawn from. Slide navigation is serialised, see <see cref="NavigateAsync"/>.</summary>
    public Task<CommandOutcome> PreviousAsync(CancellationToken cancellationToken = default) => NavigateAsync(forward: false, cancellationToken);

    /// <summary>How long a navigation waits for the state event of the previous step before it goes on with what it has.</summary>
    private static readonly TimeSpan EventGrace = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Previous/next with the rules that make a fast double tap safe:
    /// <list type="bullet">
    /// <item>navigation commands of one connection run one after the other: the second tap waits for the result of the first;</item>
    /// <item><c>expectedSeq</c> is <c>max(State.Seq, seq of the last ok result)</c>, because the event of the first step may not have
    /// arrived yet, and the server compares with its own counter;</item>
    /// <item>on <c>conflict</c> the state is refreshed; when the live slide the user saw (same item, same slide) is unchanged, only an unrelated
    /// change (for example an edit of the service outline) bumped the counter, and the command is sent once more with the fresh seq. When
    /// someone else moved the slide, nothing is retried: the user decides.</item>
    /// </list>
    /// </summary>
    private async Task<CommandOutcome> NavigateAsync(bool forward, CancellationToken cancellationToken)
    {
        await _navLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // The event of our own previous step normally follows its result within milliseconds: give it a moment, so that
            // the "slide the user saw" below is the one after that step.
            long lastOk = Interlocked.Read(ref _lastOkSeq);
            if (lastOk > State.Seq)
            {
                await WaitForSeqAsync(lastOk, EventGrace, cancellationToken).ConfigureAwait(false);
            }

            RemoteState seen = State;
            (string? itemId, int slide) = (seen.Live?.ItemId, seen.Live?.SlideIndex ?? -1);
            CommandOutcome outcome = await SendStepAsync(forward, seen.Seq, cancellationToken).ConfigureAwait(false);
            if (outcome.Kind != CommandResultKind.Conflict)
            {
                return outcome;
            }

            // Refresh: the snapshot is applied before the answer to the request arrives (same socket, same order).
            if (State.Seq < outcome.Seq)
            {
                await RequestSnapshotAsync(cancellationToken).ConfigureAwait(false);
            }

            RemoteState fresh = State;
            bool sameSlide = fresh.Synced && fresh.Live?.ItemId == itemId && (fresh.Live?.SlideIndex ?? -1) == slide;
            if (!sameSlide)
            {
                return outcome; // someone else moved the slide: the tap must not be applied to a slide the user has not seen
            }

            return await SendStepAsync(forward, fresh.Seq, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _navLock.Release();
        }
    }

    private async Task<CommandOutcome> SendStepAsync(bool forward, long stateSeq, CancellationToken cancellationToken)
    {
        long expected = Math.Max(stateSeq, Interlocked.Read(ref _lastOkSeq));
        return await ExecuteAsync(id => forward ? Commands.Next(id, expected) : Commands.Prev(id, expected), cancellationToken).ConfigureAwait(false);
    }

    // Any accepted command moved the server counter to at least outcome.Seq; the next step must expect that, even when the event has not arrived yet.
    private void NoteOk(CommandOutcome outcome)
    {
        if (!outcome.IsOk)
        {
            return;
        }

        long previous;
        do
        {
            previous = Interlocked.Read(ref _lastOkSeq);
        }
        while (outcome.Seq > previous && Interlocked.CompareExchange(ref _lastOkSeq, outcome.Seq, previous) != previous);
    }

    private async Task WaitForSeqAsync(long seq, TimeSpan timeout, CancellationToken cancellationToken)
    {
        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_state.Seq >= seq)
            {
                return;
            }

            _seqWaiters.Add((seq, done));
        }

        try
        {
            await done.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Go on with what we have: expectedSeq still covers our own previous step.
        }
        finally
        {
            lock (_gate)
            {
                _seqWaiters.RemoveAll(w => ReferenceEquals(w.Done, done));
            }
        }
    }

    /// <summary>Puts a specific slide of an item live.</summary>
    public Task<CommandOutcome> GotoSlideAsync(string itemId, int slideIndex, CancellationToken cancellationToken = default) =>
        ExecuteAsync(id => Commands.GotoSlide(id, itemId, slideIndex), cancellationToken);

    /// <summary>Puts the first slide of an item live.</summary>
    public Task<CommandOutcome> GotoItemAsync(string itemId, CancellationToken cancellationToken = default) =>
        ExecuteAsync(id => Commands.GotoItem(id, itemId), cancellationToken);

    /// <summary>Blank on or off (not a toggle).</summary>
    public Task<CommandOutcome> SetBlankAsync(bool on, CancellationToken cancellationToken = default) =>
        ExecuteAsync(id => Commands.Blank(id, on), cancellationToken);

    /// <summary>Logo on or off (not a toggle).</summary>
    public Task<CommandOutcome> SetLogoAsync(bool on, CancellationToken cancellationToken = default) =>
        ExecuteAsync(id => Commands.Logo(id, on), cancellationToken);

    /// <summary>Asks for a fresh snapshot.</summary>
    public Task<CommandOutcome> RequestSnapshotAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(Commands.SnapshotRequest, cancellationToken);

    /// <summary>Sends a command built from a new request id and waits for its result.</summary>
    public Task<CommandOutcome> ExecuteAsync(Func<string, CommandMessage> build, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(build);
        return ExecuteAsync(build(NewRequestId()), cancellationToken);
    }

    /// <summary>Sends a prepared command exactly once and waits for its result. For tests and advanced callers.</summary>
    public async Task<CommandOutcome> ExecuteAsync(CommandMessage command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ClientWebSocket? socket;
        Pending pending;
        lock (_gate)
        {
            if (_state is not { Status: ConnectionStatus.Connected, Synced: true } || _socket is not { State: WebSocketState.Open } open)
            {
                return CommandOutcome.Of(CommandResultKind.NotConnected);
            }

            if (_state.IsReadOnly && command.Name is not (CommandNames.SnapshotRequest or CommandNames.Ping))
            {
                return CommandOutcome.Of(CommandResultKind.Forbidden);
            }

            socket = open;
            pending = new Pending(new TaskCompletionSource<ResultMessage?>(TaskCreationOptions.RunContinuationsAsynchronously), Stopwatch.GetTimestamp());
            _pending[command.RequestId] = pending;
        }

        try
        {
            await SendAsync(socket, PfcJson.SerializeToUtf8(command), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            RemovePending(command.RequestId);
            cancellationToken.ThrowIfCancellationRequested();
            return CommandOutcome.Of(CommandResultKind.ConnectionLost);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.CommandTimeout);
        try
        {
            ResultMessage? result = await pending.Completion.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            if (result is null)
            {
                return CommandOutcome.Of(CommandResultKind.ConnectionLost);
            }

            TimeSpan rtt = TimeSpan.FromMilliseconds((Stopwatch.GetTimestamp() - pending.StartedAt) * TicksToMs);
            CommandOutcome translated = Translate(result, rtt);
            NoteOk(translated);
            return translated;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            RemovePending(command.RequestId);
            return CommandOutcome.Of(CommandResultKind.TimedOut);
        }
        catch (OperationCanceledException)
        {
            RemovePending(command.RequestId);
            throw;
        }
    }

    private static CommandOutcome Translate(ResultMessage r, TimeSpan rtt) => r.Status switch
    {
        ResultStatus.Ok => new CommandOutcome(CommandResultKind.Ok, null, r.Seq, rtt),
        ResultStatus.Conflict => new CommandOutcome(CommandResultKind.Conflict, r.Error, r.Seq, rtt),
        _ when r.Error == ErrorCodes.Forbidden => new CommandOutcome(CommandResultKind.Forbidden, r.Error, r.Seq, rtt),
        _ => new CommandOutcome(CommandResultKind.Rejected, r.Error, r.Seq, rtt),
    };

    private void RemovePending(string requestId)
    {
        lock (_gate)
        {
            _pending.Remove(requestId);
        }
    }

    private void FailAllPending()
    {
        Pending[] all;
        lock (_gate)
        {
            all = [.. _pending.Values];
            _pending.Clear();
            _pings.Clear();
        }

        foreach (Pending p in all)
        {
            p.Completion.TrySetResult(null);
        }
    }

    // ------------------------------------------------------------------ run loop

    private async Task RunAsync(CancellationToken stop)
    {
        int attempt = 0;
        bool everSynced = false;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                Update(s => s with
                {
                    Status = everSynced || attempt > 0 ? ConnectionStatus.Reconnecting : ConnectionStatus.Connecting,
                    Synced = false,
                    AwaitingSnapshot = false,
                    Clients = [],
                    LatencyMs = null,
                });

                SessionEnd end;
                try
                {
                    end = await RunSessionAsync(stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex) when (ex is WebSocketException or HttpRequestException or IOException or JsonException
                    or InvalidOperationException or OperationCanceledException or System.Security.Authentication.AuthenticationException)
                {
                    end = new SessionEnd(EndKind.Dropped, false);
                }

                FailAllPending();
                if (end.WasSynced)
                {
                    everSynced = true;
                    attempt = 0;
                }

                if (end.Kind is EndKind.Revoked or EndKind.Unauthorized or EndKind.Unsupported or EndKind.CertificateRejected)
                {
                    ConnectionStatus final = end.Kind switch
                    {
                        EndKind.Revoked => ConnectionStatus.Revoked,
                        EndKind.Unauthorized => ConnectionStatus.Unauthorized,
                        EndKind.Unsupported => ConnectionStatus.UnsupportedVersion,
                        _ => ConnectionStatus.CertificateRejected,
                    };
                    Update(s => s with { Status = final, Synced = false });
                    if (end.Kind == EndKind.Revoked)
                    {
                        Revoked?.Invoke();
                    }

                    if (end.Kind is EndKind.Revoked or EndKind.Unauthorized or EndKind.Unsupported)
                    {
                        break;
                    }

                    // Certificate rejected: wait for an explicit retry instead of hammering the server.
                    await _kick.Reader.WaitToReadAsync(stop).ConfigureAwait(false);
                    _kick.Reader.TryRead(out _);
                    attempt = 0;
                    continue;
                }

                Update(s => s with { Status = ConnectionStatus.Reconnecting, Synced = false });
                TimeSpan delay = DelayFor(attempt++);
                if (delay > TimeSpan.Zero)
                {
                    using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    Task wait = Task.Delay(delay, delayCts.Token);
                    Task kicked = _kick.Reader.WaitToReadAsync(delayCts.Token).AsTask();
                    await Task.WhenAny(wait, kicked).ConfigureAwait(false);
                    await delayCts.CancelAsync().ConfigureAwait(false);
                    await Task.WhenAll(wait, kicked).ContinueWith(static _ => { }, TaskScheduler.Default).ConfigureAwait(false);
                }

                _kick.Reader.TryRead(out _);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            FailAllPending();
            Update(s => s.Status is ConnectionStatus.Revoked or ConnectionStatus.Unauthorized or ConnectionStatus.UnsupportedVersion or ConnectionStatus.CertificateRejected
                ? s with { Synced = false }
                : s with { Status = ConnectionStatus.Disconnected, Synced = false });
        }
    }

    private TimeSpan DelayFor(int attempt)
    {
        IReadOnlyList<TimeSpan> delays = _options.ReconnectDelays;
        return delays.Count == 0 ? TimeSpan.FromSeconds(1) : delays[Math.Min(attempt, delays.Count - 1)];
    }

    private async Task<SessionEnd> RunSessionAsync(CancellationToken stop)
    {
        var validator = new SpkiPinValidator(_server.SpkiHash);
        using var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol(ContractConstants.WebSocketSubProtocol);
        socket.Options.KeepAliveInterval = _options.KeepAliveInterval;

        // The token also travels with the upgrade request: a server under a flood of idle sockets then knows this is a paired
        // device before it spends a slot on it. hello carries the same token.
        socket.Options.SetRequestHeader("Authorization", "Bearer " + _server.Token);
        validator.Configure(socket.Options);

        using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
        CancellationToken ct = session.Token;
        lock (_gate)
        {
            _sessionCts = session;
        }

        bool synced = false;
        Interlocked.Exchange(ref _lastOkSeq, 0); // a new connection starts from a fresh snapshot
        try
        {
            try
            {
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectCts.CancelAfter(_options.ConnectTimeout);
                await socket.ConnectAsync(_server.WebSocketUri, connectCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or HttpRequestException or OperationCanceledException or IOException)
            {
                if (validator.Rejected)
                {
                    return new SessionEnd(EndKind.CertificateRejected, false);
                }

                if (IsUnauthorizedUpgrade(socket, ex))
                {
                    return new SessionEnd(EndKind.Unauthorized, false); // the server does not know this token
                }

                if (stop.IsCancellationRequested)
                {
                    return new SessionEnd(EndKind.Stopped, false);
                }

                return new SessionEnd(EndKind.Dropped, false);
            }

            lock (_gate)
            {
                _socket = socket;
            }

            await SendAsync(socket, PfcJson.SerializeToUtf8(new HelloMessage(_options.ClientApiVersion, _options.DeviceName, _server.Token)), ct).ConfigureAwait(false);

            long lastReceived = Stopwatch.GetTimestamp();
            using var helperCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task watchdog = WatchdogAsync(session, () => Interlocked.Read(ref lastReceived), helperCts.Token);
            Task pinger = PingLoopAsync(socket, helperCts.Token);
            EndKind end = EndKind.Dropped;
            try
            {
                byte[] buffer = new byte[16 * 1024];
                var message = new ArrayBufferWriter<byte>();
                using var connectDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectDeadline.CancelAfter(_options.ConnectTimeout);
                while (!ct.IsCancellationRequested)
                {
                    message.Clear();
                    ValueWebSocketReceiveResult r;
                    do
                    {
                        CancellationToken readToken = synced ? ct : connectDeadline.Token;
                        r = await socket.ReceiveAsync(buffer.AsMemory(), readToken).ConfigureAwait(false);
                        if (r.MessageType == WebSocketMessageType.Close)
                        {
                            // The server closes with "unauthorized" when it does not know the token (and with "version" / "revoked" after a bye).
                            bool unauthorized = socket.CloseStatusDescription == ErrorCodes.Unauthorized;
                            end = unauthorized ? EndKind.Unauthorized : EndKind.Dropped;
                            goto done;
                        }

                        message.Write(buffer.AsSpan(0, r.Count));
                        if (message.WrittenCount > _options.MaxMessageBytes)
                        {
                            goto done;
                        }
                    }
                    while (!r.EndOfMessage);

                    Interlocked.Exchange(ref lastReceived, Stopwatch.GetTimestamp());
                    ServerMessage? parsed;
                    try
                    {
                        parsed = PfcJson.DeserializeServer(message.WrittenSpan);
                    }
                    catch (JsonException)
                    {
                        continue; // a message type or shape from a newer server: ignore it
                    }

                    if (parsed is null)
                    {
                        continue;
                    }

                    switch (parsed)
                    {
                        case ByeMessage bye:
                            if (bye.Reason == ByeReasons.Revoked)
                            {
                                end = EndKind.Revoked;
                            }
                            else
                            {
                                Update(s => s with { Version = new VersionProblem(null, _options.ClientApiVersion) });
                                end = EndKind.Unsupported;
                            }

                            goto done;

                        case WelcomeMessage w when w.ApiVersion != _options.ClientApiVersion:
                            Update(s => s with { Version = new VersionProblem(w.ApiVersion, _options.ClientApiVersion) });
                            end = EndKind.Unsupported;
                            goto done;

                        case ResultMessage result:
                            HandleResult(result);
                            break;

                        case PongMessage pong:
                            HandlePong(pong);
                            break;

                        default:
                            bool needSnapshot = false;
                            Update(s =>
                            {
                                ReduceResult reduced = RemoteStateReducer.Apply(s, parsed);
                                needSnapshot = reduced.NeedSnapshot;
                                return reduced.State;
                            });
                            if (parsed is SnapshotMessage)
                            {
                                synced = true;
                            }

                            if (needSnapshot)
                            {
                                _ = SendSnapshotRequestAsync(socket);
                            }

                            break;
                    }
                }

            done:
                if (end == EndKind.Dropped && stop.IsCancellationRequested)
                {
                    end = EndKind.Stopped;
                }
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException)
            {
                end = stop.IsCancellationRequested ? EndKind.Stopped : EndKind.Dropped;
            }
            finally
            {
                await helperCts.CancelAsync().ConfigureAwait(false);
                try
                {
                    await Task.WhenAll(watchdog, pinger).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }

            return new SessionEnd(end, synced);
        }
        finally
        {
            lock (_gate)
            {
                _socket = null;
                _sessionCts = null;
            }

            if (socket.State == WebSocketState.Open)
            {
                try
                {
                    using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, closeCts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
                {
                    socket.Abort();
                }
            }
        }
    }

    // ClientWebSocket reports the status of a refused upgrade through HttpStatusCode only on some paths; the message always names it.
    private static bool IsUnauthorizedUpgrade(ClientWebSocket socket, Exception ex) =>
        socket.HttpStatusCode == System.Net.HttpStatusCode.Unauthorized
        || (ex is WebSocketException && ex.Message.Contains("'401'", StringComparison.Ordinal));

    private async Task WatchdogAsync(CancellationTokenSource session, Func<long> lastReceived, CancellationToken ct)
    {
        TimeSpan period = TimeSpan.FromMilliseconds(Math.Max(100, _options.IdleTimeout.TotalMilliseconds / 4));
        using var timer = new PeriodicTimer(period);
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                double idleMs = (Stopwatch.GetTimestamp() - lastReceived()) * TicksToMs;
                if (idleMs > _options.IdleTimeout.TotalMilliseconds)
                {
                    await session.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task PingLoopAsync(ClientWebSocket socket, CancellationToken ct)
    {
        try
        {
            // First ping as soon as the snapshot is in, so the latency shows at once; then at the configured interval.
            while (!State.Synced)
            {
                await Task.Delay(25, ct).ConfigureAwait(false);
            }

            using var timer = new PeriodicTimer(_options.PingInterval);
            do
            {
                string id = NewRequestId();
                lock (_gate)
                {
                    if (_pings.Count > 8)
                    {
                        _pings.Clear();
                    }

                    _pings[id] = Stopwatch.GetTimestamp();
                }

                await SendAsync(socket, PfcJson.SerializeToUtf8(Commands.Ping(id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())), ct).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private async Task SendSnapshotRequestAsync(ClientWebSocket socket)
    {
        try
        {
            await SendAsync(socket, PfcJson.SerializeToUtf8(Commands.SnapshotRequest(NewRequestId())), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
            // The connection is going down anyway; the next one starts with a snapshot.
        }
    }

    private async Task SendAsync(ClientWebSocket socket, byte[] bytes, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, cts.Token).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    // ------------------------------------------------------------------ message handling

    private void HandleResult(ResultMessage result)
    {
        Pending? pending;
        lock (_gate)
        {
            _pending.Remove(result.RequestId, out pending);
        }

        if (pending is null)
        {
            return; // a result for a request that already timed out, or for a snapshot request
        }

        pending.Completion.TrySetResult(result);
    }

    private void HandlePong(PongMessage pong)
    {
        long started;
        lock (_gate)
        {
            if (pong.RequestId is null || !_pings.Remove(pong.RequestId, out started))
            {
                return;
            }
        }

        int ms = (int)Math.Round((Stopwatch.GetTimestamp() - started) * TicksToMs);
        Update(s => s.LatencyMs == ms ? s : s with { LatencyMs = ms });
    }

    private void Update(Func<RemoteState, RemoteState> change)
    {
        lock (_gate)
        {
            RemoteState next = change(_state);
            if (ReferenceEquals(next, _state) || next == _state)
            {
                return;
            }

            _state = next;
            _notifications.Writer.TryWrite(next);
            for (int i = _seqWaiters.Count - 1; i >= 0; i--)
            {
                if (next.Seq >= _seqWaiters[i].Seq)
                {
                    _seqWaiters[i].Done.TrySetResult();
                }
            }
        }
    }

    private async Task NotifyLoopAsync()
    {
        await foreach (RemoteState state in _notifications.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                StateChanged?.Invoke(state);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Debug.WriteLine($"StateChanged handler failed: {ex.GetType().Name}");
            }
        }
    }
}
