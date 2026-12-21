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
    /// Optional operator confirmation, called after the code was verified and before a device is stored. Return false
    /// to refuse. Guards against a LAN attacker who pairs inside the open window (see <c>PairingManager</c>).
    /// </summary>
    public Func<PairingRequest, CancellationToken, ValueTask<bool>>? PairingApprover { get; set; }

    /// <summary>Advertises the service on the local network. Default: none.</summary>
    public IServiceAdvertiser Advertiser { get; set; } = NullServiceAdvertiser.Instance;

    /// <summary>Logger factory; default: no logging.</summary>
    public Microsoft.Extensions.Logging.ILoggerFactory? LoggerFactory { get; set; }

    /// <summary>Maximum simultaneous WebSocket connections per device.</summary>
    public int MaxConnectionsPerDevice { get; set; } = 8;
}

/// <summary>A device that wants to pair, shown to <see cref="RemoteServerOptions.PairingApprover"/>.</summary>
public sealed record PairingRequest(string DeviceName, string Platform, string Role);
