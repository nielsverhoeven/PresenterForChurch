// SPDX-License-Identifier: GPL-3.0-only
using System.Net;

namespace Pfc.Server;

/// <summary>What is announced on the local network (<c>_pfc._tcp</c>).</summary>
/// <param name="InstanceName">DNS-SD instance name (the server's display name).</param>
/// <param name="Address">The address the server is bound to; only this interface is advertised.</param>
/// <param name="Port">The port the server listens on.</param>
/// <param name="SpkiHash">Base64 SPKI hash of the certificate, published as TXT <c>spki</c> so a client can pin before connecting.</param>
public sealed record ServiceAdvertisement(string InstanceName, IPAddress Address, int Port, string SpkiHash);

/// <summary>Announces the server via mDNS / DNS-SD. The default does nothing.</summary>
public interface IServiceAdvertiser : IDisposable
{
    /// <summary>Starts announcing. Must not throw for network problems: advertising is best effort.</summary>
    void Advertise(ServiceAdvertisement advertisement);

    /// <summary>Stops announcing (goodbye packet).</summary>
    void Withdraw();
}

/// <summary>Advertiser that does nothing.</summary>
public sealed class NullServiceAdvertiser : IServiceAdvertiser
{
    /// <summary>Shared instance.</summary>
    public static NullServiceAdvertiser Instance { get; } = new();

    /// <inheritdoc />
    public void Advertise(ServiceAdvertisement advertisement)
    {
    }

    /// <inheritdoc />
    public void Withdraw()
    {
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }
}
