// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Pfc.App;

/// <summary>An IPv4 address of a network card.</summary>
/// <param name="Address">The address.</param>
/// <param name="InterfaceName">Name of the card.</param>
/// <param name="Priority">Lower is better when a default is chosen.</param>
public sealed record LocalAddress(IPAddress Address, string InterfaceName, int Priority);

/// <summary>Finds the address the remote server should listen on (never "all interfaces").</summary>
public static class NetworkSelector
{
    private static readonly string[] VirtualPrefixes = ["docker", "veth", "br-", "virbr", "vmnet", "vboxnet", "vEthernet", "tailscale", "utun", "awdl", "llw", "lo", "zt", "wg"];

    /// <summary>All operational non-loopback IPv4 addresses, best first.</summary>
    public static IReadOnlyList<LocalAddress> ListAddresses()
    {
        var result = new List<LocalAddress>();
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                int priority = nic.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet => 0,
                    NetworkInterfaceType.Wireless80211 => 1,
                    _ => 2,
                };
                if (VirtualPrefixes.Any(p => nic.Name.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                {
                    priority += 10;
                }

                foreach (UnicastIPAddressInformation info in nic.GetIPProperties().UnicastAddresses)
                {
                    IPAddress a = info.Address;
                    if (a.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(a) || IsLinkLocal(a))
                    {
                        continue;
                    }

                    result.Add(new LocalAddress(a, nic.Name, priority));
                }
            }
        }
        catch (NetworkInformationException)
        {
            // No network information available: behave as "no network".
        }

        return result.OrderBy(a => a.Priority).ThenBy(a => a.InterfaceName, StringComparer.Ordinal).ToList();
    }

    /// <summary>The first operational non-loopback IPv4 address, or null.</summary>
    public static IPAddress? PickDefault()
    {
        IReadOnlyList<LocalAddress> all = ListAddresses();
        return all.Count > 0 ? all[0].Address : null;
    }

    /// <summary>True when the address belongs to one of this machine's cards (or is loopback).</summary>
    public static bool IsLocal(IPAddress address) =>
        IPAddress.IsLoopback(address) || ListAddresses().Any(a => a.Address.Equals(address));

    private static bool IsLinkLocal(IPAddress a)
    {
        byte[] b = a.GetAddressBytes();
        return b[0] == 169 && b[1] == 254;
    }
}
