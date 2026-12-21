// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Net.NetworkInformation;
using Makaretu.Dns;
using Pfc.Contracts;

namespace Pfc.Server;

/// <summary>
/// Announces <c>_pfc._tcp</c> with mDNS / DNS-SD (RFC 6762/6763) using the MIT-licensed Makaretu.Dns.Multicast.New
/// library, on the one network interface that owns the bind address. TXT records: <c>spki</c> (base64 of the pinned
/// SPKI hash) and <c>api</c> (the contract version). Best effort: failures are swallowed, the manual address always works.
/// </summary>
public sealed class MdnsServiceAdvertiser : IServiceAdvertiser
{
    private readonly object _gate = new();
    private MulticastService? _mdns;
    private ServiceDiscovery? _discovery;
    private ServiceProfile? _profile;

    /// <inheritdoc />
    public void Advertise(ServiceAdvertisement advertisement)
    {
        ArgumentNullException.ThrowIfNull(advertisement);
        lock (_gate)
        {
            Withdraw();
            try
            {
                IPAddress address = advertisement.Address;
                // Only the interface that carries the bind address; never every card of the machine.
                _mdns = new MulticastService(interfaces => interfaces.Where(n => OwnsAddress(n, address)));
                _discovery = new ServiceDiscovery(_mdns);
                _profile = new ServiceProfile(advertisement.InstanceName, ContractConstants.MdnsServiceType, (ushort)advertisement.Port, [address]);
                _profile.AddProperty("spki", advertisement.SpkiHash);
                _profile.AddProperty("api", ContractConstants.ApiVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
                _discovery.Advertise(_profile);
                _mdns.Start();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Advertising is a convenience. Without it the app still pairs by address or QR code.
                Withdraw();
            }
        }
    }

    /// <inheritdoc />
    public void Withdraw()
    {
        lock (_gate)
        {
            try
            {
                if (_discovery is not null && _profile is not null)
                {
                    _discovery.Unadvertise(_profile);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Goodbye packets are best effort.
            }

            _discovery?.Dispose();
            _mdns?.Stop();
            _mdns?.Dispose();
            _discovery = null;
            _mdns = null;
            _profile = null;
        }
    }

    /// <inheritdoc />
    public void Dispose() => Withdraw();

    private static bool OwnsAddress(NetworkInterface nic, IPAddress address)
    {
        if (IPAddress.Any.Equals(address) || IPAddress.IPv6Any.Equals(address))
        {
            return true;
        }

        try
        {
            return nic.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(address));
        }
        catch (NetworkInformationException)
        {
            return false;
        }
    }
}
