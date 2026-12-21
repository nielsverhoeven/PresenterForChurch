// SPDX-License-Identifier: GPL-3.0-only
using System.Net;

namespace Pfc.Server;

/// <summary>
/// Admission control against idle or flooding clients on an untrusted network. Pure bookkeeping (no sockets), so the per-address
/// logic is unit-testable:
/// <list type="bullet">
/// <item>sockets that have not completed <c>hello</c> yet ("anonymous") are capped globally and per source address; the lease is
/// released the moment the device authenticated, so paired phones never occupy these slots;</item>
/// <item>concurrent TCP/TLS connections are capped per source address (checked before the TLS handshake).</item>
/// </list>
/// </summary>
internal sealed class ConnectionLimiter
{
    private readonly object _gate = new();
    private readonly Dictionary<IPAddress, int> _anonymousByIp = [];
    private readonly Dictionary<IPAddress, int> _connectionsByIp = [];
    private readonly int _maxAnonymous;
    private readonly int _maxAnonymousPerIp;
    private readonly int _maxConnectionsPerIp;
    private int _anonymous;

    public ConnectionLimiter(int maxAnonymous, int maxAnonymousPerIp, int maxConnectionsPerIp)
    {
        _maxAnonymous = maxAnonymous;
        _maxAnonymousPerIp = maxAnonymousPerIp;
        _maxConnectionsPerIp = maxConnectionsPerIp;
    }

    /// <summary>Anonymous sockets right now (diagnostics and tests).</summary>
    public int Anonymous
    {
        get
        {
            lock (_gate)
            {
                return _anonymous;
            }
        }
    }

    /// <summary>Reserves a slot for a socket that has not authenticated. Dispose the lease at authentication or when the socket ends.</summary>
    public bool TryEnterAnonymous(IPAddress? address, out IDisposable? lease)
    {
        IPAddress key = Normalize(address);
        lock (_gate)
        {
            _anonymousByIp.TryGetValue(key, out int perIp);
            if (_anonymous >= _maxAnonymous || perIp >= _maxAnonymousPerIp)
            {
                lease = null;
                return false;
            }

            _anonymous++;
            _anonymousByIp[key] = perIp + 1;
        }

        lease = new Lease(() => Leave(_anonymousByIp, key, anonymous: true));
        return true;
    }

    /// <summary>Counts a new TCP connection of <paramref name="address"/>; false when that address already holds too many.</summary>
    public bool TryEnterConnection(IPAddress? address, out IDisposable? lease)
    {
        IPAddress key = Normalize(address);
        lock (_gate)
        {
            _connectionsByIp.TryGetValue(key, out int n);
            if (n >= _maxConnectionsPerIp)
            {
                lease = null;
                return false;
            }

            _connectionsByIp[key] = n + 1;
        }

        lease = new Lease(() => Leave(_connectionsByIp, key, anonymous: false));
        return true;
    }

    private void Leave(Dictionary<IPAddress, int> table, IPAddress key, bool anonymous)
    {
        lock (_gate)
        {
            if (anonymous)
            {
                _anonymous--;
            }

            if (table.TryGetValue(key, out int n))
            {
                if (n <= 1)
                {
                    table.Remove(key);
                }
                else
                {
                    table[key] = n - 1;
                }
            }
        }
    }

    internal static IPAddress Normalize(IPAddress? address)
    {
        if (address is null)
        {
            return IPAddress.None;
        }

        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }

    private sealed class Lease(Action release) : IDisposable
    {
        private Action? _release = release;

        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
