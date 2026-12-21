// SPDX-License-Identifier: GPL-3.0-only
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Pfc.Contracts;
using Pfc.Show;

namespace Pfc.Server;

/// <summary>A connected remote device.</summary>
/// <param name="ConnectionId">Unique per socket.</param>
/// <param name="DeviceId">Id of the paired device.</param>
/// <param name="DeviceName">Name shown to the operator.</param>
/// <param name="Role">One of <see cref="Roles"/>.</param>
/// <param name="ConnectedAt">When the socket was accepted.</param>
public sealed record ConnectedDevice(Guid ConnectionId, string DeviceId, string DeviceName, string Role, DateTimeOffset ConnectedAt);

/// <summary>
/// One WebSocket. A receive loop reads and executes commands; one send loop owns all writes, so a slow client can only
/// hurt itself (G-5): state frames queue up to <see cref="MaxQueuedFrames"/> and then the oldest are dropped (the
/// client is resynchronised with a snapshot), control messages are bounded and the connection is closed on overflow.
/// </summary>
internal sealed class ClientConnection
{
    public const int MaxQueuedFrames = 16;
    public const int MaxQueuedControl = 256;
    public const int MaxMessageBytes = 16 * 1024;
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(5);

    private readonly RemoteServer _server;
    private readonly WebSocket _socket;
    private readonly object _gate = new();
    private readonly Queue<StateFrame> _frames = new();
    private readonly Queue<byte[]> _control = new();
    private readonly Channel<bool> _signal = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private CancellationTokenSource _cts = null!;
    private readonly FrameCursor _cursor = new();
    private bool _overflow;
    private volatile bool _revoked;

    public ClientConnection(RemoteServer server, WebSocket socket)
    {
        _server = server;
        _socket = socket;
    }

    private static long _serials;

    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>Increasing number in connection order (a stable sort key; the clock may tick coarsely).</summary>
    public long Serial { get; } = Interlocked.Increment(ref _serials);

    /// <summary>Set after a successful hello.</summary>
    public ConnectedDevice? Info { get; private set; }

    /// <summary>Number of state frames waiting to be sent (for tests and diagnostics).</summary>
    internal int QueuedFrames
    {
        get
        {
            lock (_gate)
            {
                return _frames.Count;
            }
        }
    }

    /// <summary>Queues a state frame. Never blocks.</summary>
    public void EnqueueFrame(StateFrame frame)
    {
        lock (_gate)
        {
            if (_frames.Count >= MaxQueuedFrames)
            {
                // Drop the oldest: the next frame then has a seq gap and the sender substitutes a snapshot.
                _frames.Dequeue();
            }

            _frames.Enqueue(frame);
        }

        _signal.Writer.TryWrite(true);
    }

    /// <summary>Queues a control message (result, pong, clients). Never blocks.</summary>
    public void EnqueueControl(byte[] message)
    {
        lock (_gate)
        {
            if (_control.Count >= MaxQueuedControl)
            {
                _overflow = true;
            }
            else
            {
                _control.Enqueue(message);
            }
        }

        _signal.Writer.TryWrite(true);
    }

    /// <summary>The device was revoked: send <c>bye {revoked}</c> and close as soon as the send loop is free.</summary>
    public void Revoke()
    {
        _revoked = true;
        _signal.Writer.TryWrite(true);
    }

    public async Task RunAsync(string? headerToken, PairedDevice? headerDevice, IDisposable? anonymousLease, CancellationToken stopping)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        CancellationToken ct = _cts.Token;
        bool registered = false;
        try
        {
            HelloMessage? hello = await ReceiveHelloAsync(ct).ConfigureAwait(false);
            if (hello is null)
            {
                await CloseAsync(WebSocketCloseStatus.PolicyViolation, "hello expected").ConfigureAwait(false);
                return;
            }

            if (hello.ApiVersion != ContractConstants.ApiVersion)
            {
                await SendDirectAsync(new ByeMessage(ByeReasons.Version), ct).ConfigureAwait(false);
                await CloseAsync(WebSocketCloseStatus.NormalClosure, ByeReasons.Version).ConfigureAwait(false);
                return;
            }

            PairedDevice? device = await AuthenticateAsync(hello, headerToken, headerDevice, ct).ConfigureAwait(false);
            if (device is null)
            {
                await CloseAsync(WebSocketCloseStatus.PolicyViolation, ErrorCodes.Unauthorized).ConfigureAwait(false);
                return;
            }

            if (!device.IsActive)
            {
                await SendDirectAsync(new ByeMessage(ByeReasons.Revoked), ct).ConfigureAwait(false);
                await CloseAsync(WebSocketCloseStatus.PolicyViolation, ByeReasons.Revoked).ConfigureAwait(false);
                return;
            }

            // A known, active device: from here on this socket no longer counts against the anonymous limits.
            anonymousLease?.Dispose();
            Info = new ConnectedDevice(Id, device.Id, device.Name, device.Role, _server.Time.GetUtcNow());
            RegisterResult registration = _server.TryRegister(this);
            if (registration != RegisterResult.Ok)
            {
                if (registration == RegisterResult.Revoked)
                {
                    await SendDirectAsync(new ByeMessage(ByeReasons.Revoked), ct).ConfigureAwait(false);
                    await CloseAsync(WebSocketCloseStatus.PolicyViolation, ByeReasons.Revoked).ConfigureAwait(false);
                }
                else
                {
                    await CloseAsync(WebSocketCloseStatus.PolicyViolation, "too many connections").ConfigureAwait(false);
                }

                Info = null;
                return;
            }

            registered = true;
            await _server.Devices.TouchAsync(device.Id, _server.Time.GetUtcNow(), ct).ConfigureAwait(false);

            // Registered first, so no state change can fall between the snapshot and the first queued frame.
            ShowState state = _server.Show.State;
            SnapshotMessage snapshot = _server.Mapper.MapSnapshot(state, _server.Show.Service);
            _cursor.Reset(snapshot.Seq);
            await SendDirectAsync(new WelcomeMessage(ContractConstants.ApiVersion, _server.Options.ServerName, device.Role, device.Id), ct).ConfigureAwait(false);
            await SendDirectAsync(snapshot, ct).ConfigureAwait(false);

            Task send = SendLoopAsync(ct);
            Task receive = ReceiveLoopAsync(device, ct);
            Task first = await Task.WhenAny(send, receive).ConfigureAwait(false);
            if (first == send && _socket.State == WebSocketState.CloseSent)
            {
                // We closed (revoked, too slow): give the client a moment to echo the close frame. Cancelling a
                // pending receive would abort the socket and the client would see an unclean close.
                await ((Task)receive).WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            await _cts.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(send, receive).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            if (registered)
            {
                _server.Unregister(this);
            }

            if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                try
                {
                    using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, closeCts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException)
                {
                    _socket.Abort();
                }
            }

            _cts.Dispose();
        }
    }

    private async Task<PairedDevice?> AuthenticateAsync(HelloMessage hello, string? headerToken, PairedDevice? headerDevice, CancellationToken ct)
    {
        string? token = hello.Token ?? headerToken;
        if (token is null)
        {
            return null;
        }

        if (hello.Token is not null && headerToken is not null
            && !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(hello.Token), Encoding.UTF8.GetBytes(headerToken)))
        {
            return null;
        }

        if (headerDevice is not null && headerToken is not null && token == headerToken)
        {
            return headerDevice;
        }

        return await _server.Devices.FindByTokenAsync(token, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ receive

    private async Task<HelloMessage?> ReceiveHelloAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_server.Options.HelloTimeout);
        try
        {
            byte[]? raw = await ReceiveMessageAsync(timeout.Token).ConfigureAwait(false);
            return raw is null ? null : PfcJson.DeserializeClient(raw) as HelloMessage;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Reads one text message; null on close, binary data or an oversized message.</summary>
    private async Task<byte[]?> ReceiveMessageAsync(CancellationToken ct)
    {
        byte[] buffer = new byte[MaxMessageBytes];
        int length = 0;
        while (true)
        {
            ValueWebSocketReceiveResult r = await _socket.ReceiveAsync(buffer.AsMemory(length), ct).ConfigureAwait(false);
            if (r.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            if (r.MessageType != WebSocketMessageType.Text)
            {
                return null;
            }

            length += r.Count;
            if (r.EndOfMessage)
            {
                return buffer.AsSpan(0, length).ToArray();
            }

            if (length >= buffer.Length)
            {
                return null;
            }
        }
    }

    private async Task ReceiveLoopAsync(PairedDevice device, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _socket.State is WebSocketState.Open or WebSocketState.CloseSent)
        {
            byte[]? raw;
            try
            {
                raw = await ReceiveMessageAsync(ct).ConfigureAwait(false);
            }
            catch (WebSocketException)
            {
                return;
            }

            if (raw is null)
            {
                return;
            }

            ClientMessage? message;
            try
            {
                message = PfcJson.DeserializeClient(raw);
            }
            catch (JsonException)
            {
                return;
            }

            if (message is CommandMessage command)
            {
                Handle(device, command);
            }
            else
            {
                // A second hello, or a null message: protocol violation.
                return;
            }
        }
    }

    private void Handle(PairedDevice device, CommandMessage command)
    {
        string requestId = command.RequestId ?? string.Empty;
        if (command.Name == CommandNames.Ping)
        {
            if (!CommandDispatcher.IsAllowed(device.Role, command.Name))
            {
                return;
            }

            long serverTime = _server.Time.GetUtcNow().ToUnixTimeMilliseconds();
            EnqueueControl(PfcJson.SerializeToUtf8(new PongMessage(command.Args?.ClientTime ?? 0, serverTime, requestId)));
            return;
        }

        if (command.Name == CommandNames.SnapshotRequest)
        {
            // The snapshot itself is built when the send loop reaches this frame, from the then-current state: a snapshot
            // built now could be older than frames queued before it and would rewind the client.
            EnqueueFrame(StateFrame.Requested());
            EnqueueControl(PfcJson.SerializeToUtf8(new ResultMessage(requestId, ResultStatus.Ok, _server.Show.State.Seq)));
            return;
        }

        ResultMessage result = _server.Dispatcher.Dispatch(device.Id, device.Role, command, CommandOrigin.Remote(device.Id));
        _server.OnCommandHandled(device, command, result);
        EnqueueControl(PfcJson.SerializeToUtf8(result));
    }

    // ------------------------------------------------------------------ send

    private async Task SendLoopAsync(CancellationToken ct)
    {
        while (true)
        {
            if (_revoked)
            {
                await SendDirectAsync(new ByeMessage(ByeReasons.Revoked), ct).ConfigureAwait(false);
                await CloseAsync(WebSocketCloseStatus.PolicyViolation, ByeReasons.Revoked).ConfigureAwait(false);
                return;
            }

            StateFrame? frame = null;
            byte[]? control = null;
            bool overflow;
            lock (_gate)
            {
                overflow = _overflow;
                if (!overflow && !_frames.TryDequeue(out frame))
                {
                    _control.TryDequeue(out control);
                }
            }

            if (overflow)
            {
                await CloseAsync(WebSocketCloseStatus.PolicyViolation, "too slow").ConfigureAwait(false);
                return;
            }

            if (frame is not null)
            {
                byte[]? payload = frame.IsRequest ? SelectRequestedSnapshot() : _cursor.Select(frame);
                if (payload is not null)
                {
                    await SendBytesAsync(payload, ct).ConfigureAwait(false);
                }

                continue;
            }

            if (control is not null)
            {
                await SendBytesAsync(control, ct).ConfigureAwait(false);
                continue;
            }

            await _signal.Reader.WaitToReadAsync(ct).ConfigureAwait(false);
            _signal.Reader.TryRead(out _);
        }
    }

    private byte[]? SelectRequestedSnapshot()
    {
        ShowState state = _server.Show.State;
        var service = _server.Show.Service;
        return _cursor.SelectRequested(state.Seq, () => PfcJson.SerializeToUtf8(_server.Mapper.MapSnapshot(state, service)));
    }

    private Task SendDirectAsync(ServerMessage message, CancellationToken ct) =>
        SendBytesAsync(PfcJson.SerializeToUtf8(message), ct);

    private async Task SendBytesAsync(byte[] bytes, CancellationToken ct)
    {
        if (_socket.State != WebSocketState.Open)
        {
            return;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(SendTimeout);
        await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, cts.Token).ConfigureAwait(false);
    }

    private async Task CloseAsync(WebSocketCloseStatus status, string description)
    {
        if (_socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
        {
            return;
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await _socket.CloseOutputAsync(status, description, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException)
        {
            _socket.Abort();
        }
    }
}

/// <summary>Why a connection could (not) be registered.</summary>
internal enum RegisterResult { Ok, TooMany, Revoked }
