// SPDX-License-Identifier: GPL-3.0-only
using Android.Content;
using Android.Net.Nsd;
using Android.Net.Wifi;
using Pfc.Contracts;
using Pfc.Remote.Core;

// ResolveService and NsdServiceInfo.Host are deprecated from API 34 (replaced by RegisterServiceInfoCallback) but are the only
// calls that exist on API 29-33, which this app supports, and they keep working on newer versions.
#pragma warning disable CA1422

namespace Pfc.Remote;

/// <summary>
/// Finds PfC on the local network with <see cref="NsdManager"/> (DNS-SD <c>_pfc._tcp</c>). Best effort: any failure just
/// leaves the list empty; manual address and QR keep working. Holds a Wi-Fi multicast lock while searching.
/// </summary>
internal sealed class AndroidServiceDiscovery : IServiceDiscovery
{
    private readonly object _gate = new();
    private readonly Dictionary<string, DiscoveredServer> _found = new(StringComparer.Ordinal);
    private readonly Queue<NsdServiceInfo> _toResolve = new();
    private NsdManager? _nsd;
    private DiscoveryListener? _listener;
    private WifiManager.MulticastLock? _lock;
    private bool _resolving;

    public IReadOnlyList<DiscoveredServer> Servers
    {
        get
        {
            lock (_gate)
            {
                return [.. _found.Values.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)];
            }
        }
    }

    public event Action? Changed;

    public void StartSearching()
    {
        lock (_gate)
        {
            if (_listener is not null)
            {
                return;
            }

            try
            {
                Context context = Android.App.Application.Context;
                _nsd = (NsdManager?)context.GetSystemService(Context.NsdService);
                if (_nsd is null)
                {
                    return;
                }

                if (context.GetSystemService(Context.WifiService) is WifiManager wifi)
                {
                    _lock = wifi.CreateMulticastLock("pfc-discovery");
                    _lock?.SetReferenceCounted(false);
                    _lock?.Acquire();
                }

                _listener = new DiscoveryListener(this);
                _nsd.DiscoverServices(ContractConstants.MdnsServiceType + ".", NsdProtocol.DnsSd, _listener);
            }
            catch (Exception ex) when (ex is Java.Lang.Exception or InvalidOperationException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine($"mDNS discovery could not start: {ex.GetType().Name}");
                ReleaseLocked();
            }
        }
    }

    public void StopSearching()
    {
        lock (_gate)
        {
            try
            {
                if (_listener is not null)
                {
                    _nsd?.StopServiceDiscovery(_listener);
                }
            }
            catch (Exception ex) when (ex is Java.Lang.Exception or InvalidOperationException)
            {
                // Already stopped.
            }

            ReleaseLocked();
            _toResolve.Clear();
            _resolving = false;
            _found.Clear();
        }

        Changed?.Invoke();
    }

    public void Dispose() => StopSearching();

    private void ReleaseLocked()
    {
        _listener = null;
        try
        {
            if (_lock is { IsHeld: true })
            {
                _lock.Release();
            }
        }
        catch (Java.Lang.Exception)
        {
        }

        _lock = null;
    }

    private void OnFound(NsdServiceInfo info)
    {
        lock (_gate)
        {
            _toResolve.Enqueue(info);
        }

        ResolveNext();
    }

    private void OnLost(NsdServiceInfo info)
    {
        bool removed;
        lock (_gate)
        {
            removed = info.ServiceName is { } name && _found.Remove(name);
        }

        if (removed)
        {
            Changed?.Invoke();
        }
    }

    // NsdManager resolves one service at a time.
    private void ResolveNext()
    {
        NsdServiceInfo next;
        lock (_gate)
        {
            if (_resolving || _nsd is null || !_toResolve.TryDequeue(out NsdServiceInfo? item))
            {
                return;
            }

            next = item;
            _resolving = true;
        }

        try
        {
            _nsd.ResolveService(next, new ResolveListener(this));
        }
        catch (Exception ex) when (ex is Java.Lang.Exception or InvalidOperationException)
        {
            ResolveDone(null);
        }
    }

    private void ResolveDone(NsdServiceInfo? resolved)
    {
        bool changed = false;
        lock (_gate)
        {
            _resolving = false;
            string? host = resolved?.Host?.HostAddress;
            if (resolved is { Port: > 0, ServiceName: { } name } && !string.IsNullOrEmpty(host))
            {
                // An IPv6 link-local address would need a scope id; the user's manual entry works with IPv4 or a name.
                var server = new DiscoveredServer(name, host, resolved.Port);
                changed = !_found.TryGetValue(name, out DiscoveredServer? old) || old != server;
                _found[name] = server;
            }
        }

        if (changed)
        {
            Changed?.Invoke();
        }

        ResolveNext();
    }

    private sealed class DiscoveryListener(AndroidServiceDiscovery owner) : Java.Lang.Object, NsdManager.IDiscoveryListener
    {
        public void OnDiscoveryStarted(string? serviceType)
        {
        }

        public void OnDiscoveryStopped(string? serviceType)
        {
        }

        public void OnServiceFound(NsdServiceInfo? serviceInfo)
        {
            if (serviceInfo is not null)
            {
                owner.OnFound(serviceInfo);
            }
        }

        public void OnServiceLost(NsdServiceInfo? serviceInfo)
        {
            if (serviceInfo is not null)
            {
                owner.OnLost(serviceInfo);
            }
        }

        public void OnStartDiscoveryFailed(string? serviceType, NsdFailure errorCode)
        {
        }

        public void OnStopDiscoveryFailed(string? serviceType, NsdFailure errorCode)
        {
        }
    }

    private sealed class ResolveListener(AndroidServiceDiscovery owner) : Java.Lang.Object, NsdManager.IResolveListener
    {
        public void OnResolveFailed(NsdServiceInfo? serviceInfo, NsdFailure errorCode) => owner.ResolveDone(null);

        public void OnServiceResolved(NsdServiceInfo? serviceInfo) => owner.ResolveDone(serviceInfo);
    }
}
