// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Contracts;

namespace Pfc.Remote.Core;

/// <summary>Tunables of <see cref="RemoteConnection"/>. The defaults follow the norms of design 04.</summary>
public sealed class RemoteConnectionOptions
{
    /// <summary>Name sent in <c>hello</c> (shown to the operator and to other remotes).</summary>
    public string DeviceName { get; set; } = "Remote";

    /// <summary>Protocol version announced in <c>hello</c>. Only tests change it.</summary>
    public int ClientApiVersion { get; set; } = ContractConstants.ApiVersion;

    /// <summary>Delays before reconnect attempt 1, 2, 3, ...; the last value repeats. Norm: back within 2 s after the network returns.</summary>
    public IReadOnlyList<TimeSpan> ReconnectDelays { get; set; } =
    [
        TimeSpan.Zero,
        TimeSpan.FromMilliseconds(250),
        TimeSpan.FromMilliseconds(500),
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
    ];

    /// <summary>Time allowed for opening the socket and receiving welcome and snapshot.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(4);

    /// <summary>Time to wait for the answer to a command.</summary>
    public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Interval of the application-level ping (latency and liveness).</summary>
    public TimeSpan PingInterval { get; set; } = TimeSpan.FromSeconds(4);

    /// <summary>The connection is considered dead when nothing at all was received for this long.</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(12);

    /// <summary>WebSocket protocol-level keep-alive (pings below the application).</summary>
    public TimeSpan KeepAliveInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Largest message accepted from the server.</summary>
    public int MaxMessageBytes { get; set; } = 4 * 1024 * 1024;
}
