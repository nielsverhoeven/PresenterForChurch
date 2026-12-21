// SPDX-License-Identifier: GPL-3.0-only
using System.Net;

namespace Pfc.Server;

/// <summary>Settings of a <see cref="RemoteServer"/>.</summary>
public sealed class RemoteServerOptions
{
    /// <summary>Default TCP port.</summary>
    public const int DefaultPort = 47800;

    /// <summary>
    /// The one address to listen on (the LAN or Wi-Fi card). Default: loopback. "Any" (0.0.0.0, ::) is refused unless
    /// <see cref="AllowAllInterfaces"/> is set, because the AV network is not trusted (design 04, binding).
    /// </summary>
    public IPAddress BindAddress { get; set; } = IPAddress.Loopback;

    /// <summary>Explicit opt-in to listen on every interface. Needs <see cref="AdvertisedHost"/> for the QR code.</summary>
    public bool AllowAllInterfaces { get; set; }

    /// <summary>Host name or address written in the pairing QR code. Default: <see cref="BindAddress"/>.</summary>
    public string? AdvertisedHost { get; set; }

    /// <summary>TCP port; 0 picks a free port (tests). Default <see cref="DefaultPort"/>.</summary>
    public int Port { get; set; } = DefaultPort;

    /// <summary>Display name of this PfC instance, shown in the app and used as the mDNS instance name.</summary>
    public string ServerName { get; set; } = "Presenter for Church";

    /// <summary>Directory for the persisted certificate (<c>pfc-server.pfx</c>). Created when missing.</summary>
    public string DataDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "data");

    /// <summary>Clock for expiry, rate limits and idempotency. Tests pass a fake.</summary>
    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    /// <summary>
    /// SIMULATOR ONLY. A fixed six-digit pairing code that never expires and can be used repeatedly, so that the
    /// remote app can be tested against the simulator without an operator. Never set this in the real application.
    /// </summary>
    public string? FixedPairingCode { get; set; }

    /// <summary>
    /// Operator confirmation, called after the code was verified and before a device is stored. Return false to refuse; throw
    /// <see cref="TimeoutException"/> (or let the token expire) when nobody answered, which the phone reports as "nobody
    /// answered on the PfC computer". <b>Mandatory:</b> without an approver the server refuses to open pairing unless
    /// <see cref="AllowUnapprovedPairing"/> is set. The approver must show <see cref="PairingRequest.CheckCode"/> and the remote
    /// address (see <c>PairingManager</c> for why).
    /// </summary>
    public Func<PairingRequest, CancellationToken, ValueTask<bool>>? PairingApprover { get; set; }

    /// <summary>
    /// Explicit opt-in to pair devices without any operator confirmation (simulator, tests, <c>pfc-host --approve-all</c>).
    /// Anyone on the network who can reach the open pairing window can then pair. Never set this in the desktop application.
    /// </summary>
    public bool AllowUnapprovedPairing { get; set; }

    /// <summary>Backstop for the approver: when it has not answered after this long, the phone gets <c>approval_timeout</c> (HTTP 408). Must stay below the phone's pair/complete timeout (90 s).</summary>
    public TimeSpan PairingApprovalTimeout { get; set; } = TimeSpan.FromSeconds(75);

    /// <summary>How long a new socket may take to send <c>hello</c> before it is closed.</summary>
    public TimeSpan HelloTimeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Maximum sockets that have not completed <c>hello</c> (a lease is released the moment a device authenticates).</summary>
    public int MaxAnonymousSockets { get; set; } = 32;

    /// <summary>Maximum sockets per remote address that have not completed <c>hello</c>.</summary>
    public int MaxAnonymousSocketsPerAddress { get; set; } = 4;

    /// <summary>Maximum concurrent TCP connections per remote address (checked before the TLS handshake).</summary>
    public int MaxConnectionsPerAddress { get; set; } = 64;

    /// <summary>Advertises the service on the local network. Default: none.</summary>
    public IServiceAdvertiser Advertiser { get; set; } = NullServiceAdvertiser.Instance;

    /// <summary>Logger factory; default: no logging.</summary>
    public Microsoft.Extensions.Logging.ILoggerFactory? LoggerFactory { get; set; }

    /// <summary>Maximum simultaneous WebSocket connections per device.</summary>
    public int MaxConnectionsPerDevice { get; set; } = 8;
}

/// <summary>A device that wants to pair, shown to <see cref="RemoteServerOptions.PairingApprover"/>.</summary>
/// <param name="DeviceName">Name the device gave itself, cleaned (no control or bidi characters, length-limited): not trustworthy by itself.</param>
/// <param name="Platform">"android", "ios" or "other".</param>
/// <param name="Role">The role it would get.</param>
/// <param name="RemoteAddress">The address the request came from (or "unknown").</param>
/// <param name="RequestsForCode">How many <c>pair/start</c> requests were made for the current code. More than one means another device tried this code too.</param>
/// <param name="CheckCode">The short authentication string ("123 456"). The operator must only allow when the phone shows the same.</param>
public sealed record PairingRequest(string DeviceName, string Platform, string Role, string RemoteAddress = "unknown", int RequestsForCode = 1, string CheckCode = "");
