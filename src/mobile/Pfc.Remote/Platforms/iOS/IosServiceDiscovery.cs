// SPDX-License-Identifier: GPL-3.0-only
using Foundation;
using Pfc.Contracts;
using Pfc.Remote.Core;

// NSNetService is flagged as deprecated in newer SDKs; it is the simplest way to resolve host and port of a Bonjour service.
#pragma warning disable CA1422, CS0618

namespace Pfc.Remote;

/// <summary>
/// Finds PfC with Bonjour (<c>_pfc._tcp</c>). The first browse makes iOS ask for the local-network permission; when it is
/// refused nothing is found and the user enters the address by hand (or scans the QR code). Best effort.
/// </summary>
/// <remarks>UNVERIFIED on a device: written from the Foundation documentation; see src/mobile/AGENTS.md.</remarks>
internal sealed class IosServiceDiscovery : IServiceDiscovery
{
    private readonly object _gate = new();
    private readonly Dictionary<string, DiscoveredServer> _found = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NSNetService> _resolving = new(StringComparer.Ordinal);
    private NSNetServiceBrowser? _browser;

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
            if (_browser is not null)
            {
                return;
            }

            _browser = new NSNetServiceBrowser();
            _browser.FoundService += OnFound;
            _browser.ServiceRemoved += OnRemoved;
            _browser.SearchForServices(ContractConstants.MdnsServiceType + ".", "local.");
        }
    }

    public void StopSearching()
    {
        lock (_gate)
        {
            if (_browser is not null)
            {
                _browser.FoundService -= OnFound;
                _browser.ServiceRemoved -= OnRemoved;
                _browser.Stop();
                _browser = null;
            }

            foreach (NSNetService service in _resolving.Values)
            {
                service.AddressResolved -= OnResolved;
                service.ResolveFailure -= OnNotResolved;
                service.Stop();
            }

            _resolving.Clear();
            _found.Clear();
        }

        Changed?.Invoke();
    }

    public void Dispose() => StopSearching();

    private void OnFound(object? sender, NSNetServiceEventArgs e)
    {
        NSNetService service = e.Service;
        lock (_gate)
        {
            _resolving[service.Name] = service; // keep a reference until it is resolved
        }

        service.AddressResolved += OnResolved;
        service.ResolveFailure += OnNotResolved;
        service.Resolve(5);
    }

    // A service that cannot be resolved (it vanished, or the network is down) must not stay referenced for ever.
    private void OnNotResolved(object? sender, NSNetServiceErrorEventArgs e)
    {
        if (sender is not NSNetService service)
        {
            return;
        }

        lock (_gate)
        {
            _resolving.Remove(service.Name);
        }

        service.AddressResolved -= OnResolved;
        service.ResolveFailure -= OnNotResolved;
    }

    private void OnResolved(object? sender, EventArgs e)
    {
        if (sender is not NSNetService service)
        {
            return;
        }

        string host = (service.HostName ?? string.Empty).TrimEnd('.');
        int port = (int)service.Port;
        bool changed = false;
        lock (_gate)
        {
            _resolving.Remove(service.Name);
            if (host.Length > 0 && port > 0)
            {
                var server = new DiscoveredServer(service.Name, host, port);
                changed = !_found.TryGetValue(service.Name, out DiscoveredServer? old) || old != server;
                _found[service.Name] = server;
            }
        }

        service.AddressResolved -= OnResolved;
        service.ResolveFailure -= OnNotResolved;
        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private void OnRemoved(object? sender, NSNetServiceEventArgs e)
    {
        bool removed;
        lock (_gate)
        {
            _resolving.Remove(e.Service.Name);
            removed = _found.Remove(e.Service.Name);
        }

        if (removed)
        {
            Changed?.Invoke();
        }
    }
}
