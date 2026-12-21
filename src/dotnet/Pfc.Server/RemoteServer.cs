// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pfc.Contracts;
using Pfc.Show;

namespace Pfc.Server;

/// <summary>Information about a handled remote command, for logs and the operator UI.</summary>
/// <param name="DeviceId">Device that sent it.</param>
/// <param name="DeviceName">Name of that device.</param>
/// <param name="Command">Command name (<see cref="CommandNames"/>).</param>
/// <param name="RequestId">Request id of the command.</param>
/// <param name="Status">Result status (<see cref="ResultStatus"/>).</param>
/// <param name="Error">Error code, when not ok.</param>
/// <param name="Seq">Server sequence number after handling.</param>
public sealed record RemoteCommandInfo(string DeviceId, string DeviceName, string Command, string RequestId, string Status, string? Error, long Seq);

/// <summary>
/// The remote-control server (design 04, spec B09): HTTPS and WSS with a self-signed certificate on one address,
/// pairing, token authentication with roles, a snapshot-plus-events WebSocket and a REST subset for Companion. Hosted in
/// the desktop process; it has no UI dependency.
/// </summary>
/// <remarks>
/// <para><b>Sequence numbers.</b> The wire <c>seq</c> <i>is</i> <see cref="ShowState.Seq"/>: one counter, owned by
/// <see cref="ShowController"/>, bumped by every state change. A client's <c>expectedSeq</c> is therefore compared by the
/// controller against the very number the client saw in its last <c>event</c>/<c>snapshot</c>/<c>result</c>. A gap
/// means missed state; the server itself replaces events a slow connection missed by a snapshot.</para>
/// <para>If one state change alters both the service outline and the live state, a <c>snapshot</c> is sent instead
/// of an <c>event</c> (one message per seq). If only the outline changed, <c>service.changed</c> is sent.</para>
/// <para><b>Threading (G-5).</b> <see cref="ShowController.StateChanged"/> only enqueues; a broadcaster task maps and
/// serialises each state once; each connection has its own queue and send loop. Network I/O never runs on the
/// show's command path. A <c>result</c> and the <c>event</c> of the same command may arrive in either order.</para>
/// </remarks>
public sealed class RemoteServer : IAsyncDisposable
{
    private readonly RemoteServerOptions _options;
    private readonly ShowController _show;
    private readonly IRemoteDeviceStore _devices;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly PairingManager _pairing;
    private readonly CommandDispatcher _dispatcher;
    private readonly StateMapper _mapper = new();
    private readonly ConcurrentDictionary<Guid, ClientConnection> _connections = new();
    private readonly Channel<ShowState> _stateQueue = Channel.CreateUnbounded<ShowState>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _stopping = new();
    private readonly object _lifecycle = new();
    private WebApplication? _app;
    private X509Certificate2? _certificate;
    private Task? _broadcaster;
    private byte[] _spkiHash = [];
    private readonly ConnectionLimiter _limiter;
    private readonly HashSet<string> _revokedIds = new(StringComparer.Ordinal);
    private int _started;
    private IPEndPoint? _endpoint;

    /// <summary>Creates a server. Nothing is bound until <see cref="StartAsync"/>.</summary>
    public RemoteServer(RemoteServerOptions options, ShowController show, IRemoteDeviceStore devices)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(show);
        ArgumentNullException.ThrowIfNull(devices);
        if ((IPAddress.Any.Equals(options.BindAddress) || IPAddress.IPv6Any.Equals(options.BindAddress)) && !options.AllowAllInterfaces)
        {
            throw new ArgumentException("Binding to all interfaces needs RemoteServerOptions.AllowAllInterfaces; choose one network card instead.", nameof(options));
        }

        if (options.Port is < 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Port out of range.");
        }

        _options = options;
        _show = show;
        _devices = devices;
        _time = options.TimeProvider;
        _log = (options.LoggerFactory ?? Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance).CreateLogger("Pfc.Server");
        _pairing = new PairingManager(_time, options.FixedPairingCode);
        _pairing.ActivityChanged += () => PairingAttemptsChanged?.Invoke();
        _limiter = new ConnectionLimiter(options.MaxAnonymousSockets, options.MaxAnonymousSocketsPerAddress, options.MaxConnectionsPerAddress);
        _dispatcher = new CommandDispatcher(show, _time);
    }

    // ------------------------------------------------------------------ public surface

    /// <summary>The address and port the server listens on; null until started. The port is the real one when 0 was requested.</summary>
    public IPEndPoint? Endpoint => _endpoint;

    /// <summary>Base64 SHA-256 of the certificate's SubjectPublicKeyInfo (the value clients pin); null until started.</summary>
    public string? SpkiHash => _spkiHash.Length == 0 ? null : Convert.ToBase64String(_spkiHash);

    /// <summary>True while a pairing window is open.</summary>
    public bool IsPairingOpen => _pairing.IsOpen;

    /// <summary>Recent pairing activity per source address (requests, wrong codes, blocked), most recent first.</summary>
    public IReadOnlyList<PairingAttemptInfo> PairingAttempts => _pairing.Activity;

    /// <summary>Raised when <see cref="PairingAttempts"/> changed. May be raised on any thread; keep handlers fast.</summary>
    public event Action? PairingAttemptsChanged;

    /// <summary>Raised when a device finished pairing. May be raised on any thread.</summary>
    public event Action<PairedDevice>? DevicePaired;

    /// <summary>Raised when a device's WebSocket was accepted. May be raised on any thread.</summary>
    public event Action<ConnectedDevice>? ClientConnected;

    /// <summary>Raised when a device's WebSocket ended. May be raised on any thread.</summary>
    public event Action<ConnectedDevice>? ClientDisconnected;

    /// <summary>Raised after <see cref="ConnectedClients"/> changed (connect or disconnect). May be raised on any thread.</summary>
    public event Action? ConnectedClientsChanged;

    /// <summary>Raised after a remote or REST command was handled. May be raised on any thread; keep handlers fast.</summary>
    public event Action<RemoteCommandInfo>? CommandHandled;

    /// <summary>The currently connected sockets, oldest first.</summary>
    public IReadOnlyList<ConnectedDevice> ConnectedClients =>
        _connections.Values.OrderBy(c => c.Serial).Select(c => c.Info).Where(i => i is not null).Select(i => i!).ToArray();

    /// <summary>Starts listening. Generates the certificate on first use.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("The server was already started.");
        }

        IPAddress bind = _options.BindAddress;
        _certificate = ServerCertificate.LoadOrCreate(_options.DataDirectory, bind, _time);
        _spkiHash = PairingProof.ComputeSpkiHash(_certificate);

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        if (_options.LoggerFactory is { } factory)
        {
            builder.Services.AddSingleton(factory);
        }

        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 16 * 1024;
            k.Limits.MaxConcurrentConnections = 256;
            k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
            k.Listen(bind, _options.Port, listen =>
            {
                listen.Protocols = HttpProtocols.Http1;

                // Before the TLS handshake: one address cannot hold hundreds of connections.
                listen.Use(next => async connection =>
                {
                    if (!_limiter.TryEnterConnection((connection.RemoteEndPoint as IPEndPoint)?.Address, out IDisposable? slot))
                    {
                        connection.Abort();
                        return;
                    }

                    using (slot)
                    {
                        await next(connection).ConfigureAwait(false);
                    }
                });
                listen.UseHttps(new Microsoft.AspNetCore.Server.Kestrel.Https.HttpsConnectionAdapterOptions
                {
                    HandshakeTimeout = TimeSpan.FromSeconds(5),
                    ServerCertificate = _certificate,
                    SslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
                });
            });
        });

        WebApplication app = builder.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });
        MapEndpoints(app);

        _show.StateChanged += OnStateChanged;
        _broadcaster = Task.Run(() => BroadcastLoopAsync(_show.State), CancellationToken.None);
        try
        {
            await app.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Do not leak the half-started host (its listeners, threads, certificate handle) or the broadcaster.
            _show.StateChanged -= OnStateChanged;
            _stateQueue.Writer.TryComplete();
            try
            {
                await _broadcaster.ConfigureAwait(false);
            }
            finally
            {
                _broadcaster = null;
                await app.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }

        _app = app;
        string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var uri = new Uri(address);
        _endpoint = new IPEndPoint(bind, uri.Port);
        _options.Advertiser.Advertise(new ServiceAdvertisement(_options.ServerName, bind, uri.Port, Convert.ToBase64String(_spkiHash)));
    }

    /// <summary>Stops listening and closes every connection.</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        _show.StateChanged -= OnStateChanged;
        _options.Advertiser.Withdraw();
        _pairing.Cancel();
        await _stopping.CancelAsync().ConfigureAwait(false);
        _stateQueue.Writer.TryComplete();
        WebApplication? app = _app;
        _app = null;
        if (app is not null)
        {
            await app.StopAsync(cancellationToken).ConfigureAwait(false);
            await app.DisposeAsync().ConfigureAwait(false);
        }

        if (_broadcaster is not null)
        {
            await _broadcaster.ConfigureAwait(false);
            _broadcaster = null;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _options.Advertiser.Dispose();
        _certificate?.Dispose();
        _stopping.Dispose();
    }

    /// <summary>
    /// Opens a pairing window (replacing any open one): a six-digit code valid for two minutes, single use, and the QR
    /// payload. Call after <see cref="StartAsync"/>.
    /// </summary>
    public PairingOffer BeginPairing(string role = Roles.Remote)
    {
        if (_endpoint is null)
        {
            throw new InvalidOperationException("The server is not started.");
        }

        if (_options.PairingApprover is null && !_options.AllowUnapprovedPairing)
        {
            throw new InvalidOperationException("Pairing needs an operator approver (RemoteServerOptions.PairingApprover); AllowUnapprovedPairing must be set explicitly to pair without one.");
        }

        (string code, DateTimeOffset expires, string offerRole) = _pairing.Begin(role);
        string host = _options.AdvertisedHost ?? _options.BindAddress.ToString();
        string qr = new PairingQr(host, _endpoint.Port, Convert.ToBase64String(_spkiHash), code, _options.ServerName).Format();
        return new PairingOffer(code, expires, offerRole, qr);
    }

    /// <summary>Closes the pairing window.</summary>
    public void CancelPairing() => _pairing.Cancel();

    /// <summary>All paired devices, newest first (including revoked ones).</summary>
    public async Task<IReadOnlyList<PairedDevice>> ListDevicesAsync(CancellationToken cancellationToken = default) =>
        await _devices.ListAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>Revokes a device: its token stops working and its sockets receive <c>bye {revoked}</c> and are closed at once.</summary>
    /// <returns>False when the device is unknown or was already revoked.</returns>
    public async Task<bool> RevokeDeviceAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(deviceId);

        // First remember the id: a socket that is in the middle of hello is refused at registration (TryRegister), so it cannot
        // slip through between "close the sockets" and "store the revocation".
        lock (_lifecycle)
        {
            _revokedIds.Add(deviceId);
        }

        bool revoked = await _devices.RevokeAsync(deviceId, _time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        _dispatcher.Forget(deviceId);
        foreach (ClientConnection c in _connections.Values)
        {
            if (c.Info?.DeviceId == deviceId)
            {
                c.Revoke();
            }
        }

        return revoked;
    }

    // ------------------------------------------------------------------ internals used by ClientConnection

    internal TimeProvider Time => _time;
    internal ShowController Show => _show;
    internal IRemoteDeviceStore Devices => _devices;
    internal RemoteServerOptions Options => _options;
    internal StateMapper Mapper => _mapper;
    internal CommandDispatcher Dispatcher => _dispatcher;
    internal int ConnectionCount => _connections.Count;

    internal RegisterResult TryRegister(ClientConnection connection)
    {
        string deviceId = connection.Info!.DeviceId;
        lock (_lifecycle)
        {
            if (_revokedIds.Contains(deviceId))
            {
                return RegisterResult.Revoked;
            }

            if (_connections.Values.Count(c => c.Info?.DeviceId == deviceId) >= _options.MaxConnectionsPerDevice)
            {
                return RegisterResult.TooMany;
            }

            _connections[connection.Id] = connection;
        }

        ClientConnected?.Invoke(connection.Info);
        PublishClients();
        return RegisterResult.Ok;
    }

    internal void Unregister(ClientConnection connection)
    {
        if (_connections.TryRemove(connection.Id, out _) && connection.Info is { } info)
        {
            ClientDisconnected?.Invoke(info);
            PublishClients();
        }
    }

    internal void OnCommandHandled(PairedDevice device, CommandMessage command, ResultMessage result) =>
        CommandHandled?.Invoke(new RemoteCommandInfo(device.Id, device.Name, command.Name, result.RequestId, result.Status, result.Error, result.Seq));

    private void PublishClients()
    {
        ConnectedClient[] list = _connections.Values.OrderBy(c => c.Serial).Select(c => c.Info).Where(i => i is not null)
            .Select(i => new ConnectedClient(i!.DeviceName, i.Role)).ToArray();
        byte[] bytes = PfcJson.SerializeToUtf8(new ClientsMessage(list));
        foreach (ClientConnection c in _connections.Values)
        {
            c.EnqueueControl(bytes);
        }

        ConnectedClientsChanged?.Invoke();
    }

    // ------------------------------------------------------------------ state broadcast

    // Must return immediately: it runs on the thread that issued the show command.
    private void OnStateChanged(ShowState state) => _stateQueue.Writer.TryWrite(state);

    private async Task BroadcastLoopAsync(ShowState initial)
    {
        long lastSeq = initial.Seq;
        Pfc.Show.ServiceOutline? lastOutline = initial.Service;
        LiveState lastLive = StateMapper.MapLive(initial, _show.Service);
        await foreach (ShowState state in _stateQueue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            if (state.Seq <= lastSeq)
            {
                continue;
            }

            lastSeq = state.Seq;
            try
            {
                BroadcastTestHook?.Invoke(state);
                var service = _show.Service;
                LiveState live = StateMapper.MapLive(state, service);
                bool outlineChanged = !ReferenceEquals(state.Service, lastOutline);
                Contracts.ServiceOutline outline = _mapper.MapOutline(state.Service);
                long seq = state.Seq;
                ServerMessage primary = !outlineChanged
                    ? new EventMessage(seq, live)
                    : StateMapper.Same(live, lastLive)
                        ? new ServiceChangedMessage(seq, outline)
                        : new SnapshotMessage(seq, outline, live);
                var frame = new StateFrame(seq, PfcJson.SerializeToUtf8(primary), () => PfcJson.SerializeToUtf8(new SnapshotMessage(seq, outline, live)));
                lastOutline = state.Service;
                lastLive = live;
                foreach (ClientConnection c in _connections.Values)
                {
                    c.EnqueueFrame(frame);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // One state that cannot be mapped must never stop the broadcasts: log it and carry on. Clients notice the
                // sequence gap at the next state and are resynchronised with a snapshot; the ones connected now get one at once.
                BroadcastFailed(_log, state.Seq, ex);
                foreach (ClientConnection c in _connections.Values)
                {
                    c.EnqueueFrame(StateFrame.Requested());
                }
            }
        }
    }

    private static readonly Action<ILogger, long, Exception?> BroadcastFailed =
        LoggerMessage.Define<long>(LogLevel.Error, new EventId(1, nameof(BroadcastFailed)), "Mapping state {Seq} for the remote clients failed; the broadcast continues.");

    /// <summary>Test seam: runs for every state before it is mapped; a throw simulates a mapping failure.</summary>
    internal Action<ShowState>? BroadcastTestHook { get; set; }

    // ------------------------------------------------------------------ HTTP

    private void MapEndpoints(WebApplication app)
    {
        app.MapPost(ApiPaths.PairStart, HandlePairStartAsync);
        app.MapPost(ApiPaths.PairComplete, HandlePairCompleteAsync);
        app.Map(ApiPaths.WebSocket, HandleWebSocketAsync);
        app.MapGet(ApiPaths.State, ctx => RestAsync(ctx, null, StateRequest));
        app.MapPost(ApiPaths.Next, ctx => RestAsync(ctx, CommandNames.SlideNext, StepRequestAsync));
        app.MapPost(ApiPaths.Previous, ctx => RestAsync(ctx, CommandNames.SlidePrev, StepRequestAsync));
        app.MapPost(ApiPaths.GotoItem, ctx => RestAsync(ctx, CommandNames.ItemGoto, GotoRequestAsync));
        app.MapPost(ApiPaths.Blank, ctx => RestAsync(ctx, CommandNames.OutputBlank, OnOffRequestAsync));
        app.MapPost(ApiPaths.Logo, ctx => RestAsync(ctx, CommandNames.OutputLogo, OnOffRequestAsync));
        app.MapPost(ApiPaths.Clear, ctx => RestAsync(ctx, CommandNames.OutputClear, ClearRequestAsync));
    }

    private static async Task WriteJsonAsync<T>(HttpContext ctx, int status, T value, JsonTypeInfo<T> info)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        await JsonSerializer.SerializeAsync(ctx.Response.Body, value, info, ctx.RequestAborted).ConfigureAwait(false);
    }

    private static Task WriteErrorAsync(HttpContext ctx, int status, string code, string? message = null, int? retryAfter = null)
    {
        if (retryAfter is { } r)
        {
            ctx.Response.Headers.RetryAfter = r.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return WriteJsonAsync(ctx, status, new ErrorResponse(code, message, retryAfter), PfcJsonContext.Default.ErrorResponse);
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpContext ctx, JsonTypeInfo<T> info) where T : class
    {
        try
        {
            return await JsonSerializer.DeserializeAsync(ctx.Request.Body, info, ctx.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (Microsoft.AspNetCore.Http.BadHttpRequestException)
        {
            return null;
        }
    }

    private async Task HandlePairStartAsync(HttpContext ctx)
    {
        PairStartRequest? request = await ReadJsonAsync(ctx, PfcJsonContext.Default.PairStartRequest).ConfigureAwait(false);
        if (request is null)
        {
            await WriteErrorAsync(ctx, StatusCodes.Status400BadRequest, ErrorCodes.Invalid).ConfigureAwait(false);
            return;
        }

        PairStartOutcome o = _pairing.Start(request, _options.ServerName, _spkiHash, ctx.Connection.RemoteIpAddress);
        if (o.Status == PairingStatus.Ok)
        {
            await WriteJsonAsync(ctx, StatusCodes.Status200OK, o.Response!, PfcJsonContext.Default.PairStartResponse).ConfigureAwait(false);
        }
        else
        {
            await WritePairingErrorAsync(ctx, o.Status, o.RetryAfterSeconds, o.Message).ConfigureAwait(false);
        }
    }

    private async Task HandlePairCompleteAsync(HttpContext ctx)
    {
        PairCompleteRequest? request = await ReadJsonAsync(ctx, PfcJsonContext.Default.PairCompleteRequest).ConfigureAwait(false);
        if (request is null)
        {
            await WriteErrorAsync(ctx, StatusCodes.Status400BadRequest, ErrorCodes.Invalid).ConfigureAwait(false);
            return;
        }

        PairingManager.Verified v = _pairing.Verify(request, ctx.Connection.RemoteIpAddress);
        if (v.Status != PairingStatus.Ok)
        {
            await WritePairingErrorAsync(ctx, v.Status, v.RetryAfterSeconds, "Wrong or expired code.").ConfigureAwait(false);
            return;
        }

        PairingRequest who = v.Request!;
        if (_options.PairingApprover is { } approve)
        {
            bool approved;
            using var approval = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            approval.CancelAfter(_options.PairingApprovalTimeout);
            try
            {
                approved = await approve(who, approval.Token).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                await WriteErrorAsync(ctx, StatusCodes.Status408RequestTimeout, ErrorCodes.ApprovalTimeout, "Nobody answered the pairing prompt.").ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (!ctx.RequestAborted.IsCancellationRequested)
            {
                await WriteErrorAsync(ctx, StatusCodes.Status408RequestTimeout, ErrorCodes.ApprovalTimeout, "Nobody answered the pairing prompt.").ConfigureAwait(false);
                return;
            }

            if (!approved)
            {
                await WriteErrorAsync(ctx, StatusCodes.Status403Forbidden, ErrorCodes.Forbidden, "Pairing was refused.").ConfigureAwait(false);
                return;
            }
        }
        else if (!_options.AllowUnapprovedPairing)
        {
            await WriteErrorAsync(ctx, StatusCodes.Status403Forbidden, ErrorCodes.Forbidden, "This server has no operator approval for pairing.").ConfigureAwait(false);
            return;
        }

        string token = PairingProof.ToBase64Url(RandomNumberGenerator.GetBytes(32));
        var device = new PairedDevice(Guid.NewGuid().ToString("N"), who.DeviceName, who.Role, who.Platform, _time.GetUtcNow(), null, null);
        await _devices.AddAsync(device, token, ctx.RequestAborted).ConfigureAwait(false);
        DevicePaired?.Invoke(device);
        await WriteJsonAsync(ctx, StatusCodes.Status200OK, new PairCompleteResponse(token, device.Id, device.Role), PfcJsonContext.Default.PairCompleteResponse).ConfigureAwait(false);
    }

    private static Task WritePairingErrorAsync(HttpContext ctx, PairingStatus status, int retryAfter, string? message) => status switch
    {
        PairingStatus.RateLimited => WriteErrorAsync(ctx, StatusCodes.Status429TooManyRequests, ErrorCodes.RateLimited, "Too many attempts", retryAfter),
        PairingStatus.Invalid => WriteErrorAsync(ctx, StatusCodes.Status400BadRequest, ErrorCodes.Invalid, message),
        PairingStatus.NotOpen => WriteErrorAsync(ctx, StatusCodes.Status404NotFound, ErrorCodes.NotFound, message),
        PairingStatus.Forbidden => WriteErrorAsync(ctx, StatusCodes.Status403Forbidden, ErrorCodes.Forbidden, message),
        _ => WriteErrorAsync(ctx, StatusCodes.Status401Unauthorized, ErrorCodes.Unauthorized, message),
    };

    // ------------------------------------------------------------------ authentication

    private static string? BearerToken(HttpRequest request)
    {
        string? header = request.Headers.Authorization.FirstOrDefault();
        const string prefix = "Bearer ";
        return header is not null && header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && header.Length > prefix.Length
            ? header[prefix.Length..].Trim()
            : null;
    }

    private async Task<PairedDevice?> AuthenticateAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 256)
        {
            return null;
        }

        PairedDevice? device = await _devices.FindByTokenAsync(token, ct).ConfigureAwait(false);
        return device is { IsActive: true } ? device : null;
    }

    // ------------------------------------------------------------------ WebSocket

    private async Task HandleWebSocketAsync(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest)
        {
            await WriteErrorAsync(ctx, StatusCodes.Status400BadRequest, ErrorCodes.Invalid, "WebSocket upgrade expected.").ConfigureAwait(false);
            return;
        }

        string? headerToken = BearerToken(ctx.Request);
        PairedDevice? headerDevice = null;
        if (headerToken is not null)
        {
            PairedDevice? known = headerToken.Length <= 256
                ? await _devices.FindByTokenAsync(headerToken, ctx.RequestAborted).ConfigureAwait(false)
                : null;
            if (known is null)
            {
                await WriteErrorAsync(ctx, StatusCodes.Status401Unauthorized, ErrorCodes.Unauthorized).ConfigureAwait(false);
                return;
            }

            // A revoked device is let through as an anonymous socket so that hello can tell it "revoked" explicitly.
            headerDevice = known.IsActive ? known : null;
        }

        // A socket whose token was already proven at the upgrade never counts against the anonymous limits, so a flood of
        // idle sockets cannot keep paired phones out. Everyone else holds a lease until hello succeeds.
        IDisposable? lease = null;
        if (headerDevice is null && !_limiter.TryEnterAnonymous(ctx.Connection.RemoteIpAddress, out lease))
        {
            await WriteErrorAsync(ctx, StatusCodes.Status503ServiceUnavailable, ErrorCodes.RateLimited).ConfigureAwait(false);
            return;
        }

        try
        {
            string? sub = ctx.WebSockets.WebSocketRequestedProtocols.Contains(ContractConstants.WebSocketSubProtocol) ? ContractConstants.WebSocketSubProtocol : null;
            using WebSocket socket = await ctx.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext { SubProtocol = sub }).ConfigureAwait(false);
            var connection = new ClientConnection(this, socket);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token, ctx.RequestAborted);
            await connection.RunAsync(headerToken, headerDevice, lease, linked.Token).ConfigureAwait(false);
        }
        finally
        {
            lease?.Dispose();
        }
    }

    // ------------------------------------------------------------------ REST (Companion)

    private async Task RestAsync(HttpContext ctx, string? commandName, Func<HttpContext, string, Task<CommandMessage?>> read)
    {
        PairedDevice? device = await AuthenticateAsync(BearerToken(ctx.Request), ctx.RequestAborted).ConfigureAwait(false);
        if (device is null)
        {
            await WriteErrorAsync(ctx, StatusCodes.Status401Unauthorized, ErrorCodes.Unauthorized).ConfigureAwait(false);
            return;
        }

        if (commandName is null)
        {
            ShowState state = _show.State;
            SnapshotMessage s = _mapper.MapSnapshot(state, _show.Service);
            await WriteJsonAsync(ctx, StatusCodes.Status200OK, new StateResponse(s.Seq, s.Service, s.State), PfcJsonContext.Default.StateResponse).ConfigureAwait(false);
            return;
        }

        CommandMessage? command = await read(ctx, commandName).ConfigureAwait(false);
        if (command is null)
        {
            await WriteErrorAsync(ctx, StatusCodes.Status400BadRequest, ErrorCodes.Invalid).ConfigureAwait(false);
            return;
        }

        // With a requestId the command is idempotent like on the WebSocket; without one it is executed every time.
        ResultMessage result = command.RequestId == RestAnonymousId
            ? _dispatcher.RunUnremembered(device.Role, command, CommandOrigin.Api(device.Id))
            : _dispatcher.Dispatch(device.Id, device.Role, command, CommandOrigin.Api(device.Id));
        OnCommandHandled(device, command, result);
        int status = result.Status switch
        {
            ResultStatus.Ok => StatusCodes.Status200OK,
            ResultStatus.Conflict => StatusCodes.Status409Conflict,
            _ => result.Error switch
            {
                ErrorCodes.Forbidden => StatusCodes.Status403Forbidden,
                ErrorCodes.NotFound => StatusCodes.Status404NotFound,
                _ => StatusCodes.Status400BadRequest,
            },
        };
        if (status is StatusCodes.Status200OK or StatusCodes.Status409Conflict)
        {
            await WriteJsonAsync(ctx, status, new CommandResponse(result.Status, result.Seq, result.Error), PfcJsonContext.Default.CommandResponse).ConfigureAwait(false);
        }
        else
        {
            await WriteErrorAsync(ctx, status, result.Error ?? ErrorCodes.Invalid).ConfigureAwait(false);
        }
    }

    private static Task<CommandMessage?> StateRequest(HttpContext ctx, string name) => Task.FromResult<CommandMessage?>(null);

    private const string RestAnonymousId = "rest";

    private static string RestId(string? requestId) => string.IsNullOrEmpty(requestId) ? RestAnonymousId : requestId;

    private static async Task<CommandMessage?> StepRequestAsync(HttpContext ctx, string name)
    {
        // The body is optional. Do not trust Content-Length: a chunked body has none.
        byte[] raw;
        try
        {
            using var buffer = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(buffer, ctx.RequestAborted).ConfigureAwait(false);
            raw = buffer.ToArray();
        }
        catch (Microsoft.AspNetCore.Http.BadHttpRequestException)
        {
            return null;
        }

        if (raw.Length == 0)
        {
            return new CommandMessage(RestAnonymousId, name, null);
        }

        StepRequest? body;
        try
        {
            body = JsonSerializer.Deserialize(raw, PfcJsonContext.Default.StepRequest);
        }
        catch (JsonException)
        {
            return null;
        }

        return body is null ? null : new CommandMessage(RestId(body.RequestId), name, body.ExpectedSeq);
    }

    private static async Task<CommandMessage?> GotoRequestAsync(HttpContext ctx, string name)
    {
        GotoItemRequest? body = await ReadJsonAsync(ctx, PfcJsonContext.Default.GotoItemRequest).ConfigureAwait(false);
        return body is null ? null : new CommandMessage(RestId(body.RequestId), name, null, new CommandArgs(ItemId: body.ItemId));
    }

    private static async Task<CommandMessage?> OnOffRequestAsync(HttpContext ctx, string name)
    {
        OnOffRequest? body = await ReadJsonAsync(ctx, PfcJsonContext.Default.OnOffRequest).ConfigureAwait(false);
        return body is null ? null : new CommandMessage(RestId(body.RequestId), name, null, new CommandArgs(On: body.On));
    }

    private static async Task<CommandMessage?> ClearRequestAsync(HttpContext ctx, string name)
    {
        ClearRequest? body = await ReadJsonAsync(ctx, PfcJsonContext.Default.ClearRequest).ConfigureAwait(false);
        return body is null ? null : new CommandMessage(RestId(body.RequestId), name, null, new CommandArgs(Layer: body.Layer));
    }
}
