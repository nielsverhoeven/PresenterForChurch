// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Remote.Core;

/// <summary>Storage for secrets (the pairing token and the pinned certificate hash). Backed by the OS keystore on a device.</summary>
public interface ISecureStore
{
    /// <summary>Reads a value; null when absent.</summary>
    Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Writes a value.</summary>
    Task SetAsync(string key, string value, CancellationToken cancellationToken = default);

    /// <summary>Deletes a value; no error when absent.</summary>
    Task RemoveAsync(string key, CancellationToken cancellationToken = default);
}

/// <summary>Volatile <see cref="ISecureStore"/> for tests and previews.</summary>
public sealed class InMemorySecureStore : ISecureStore
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _values = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
        Task.FromResult(_values.TryGetValue(key, out string? v) ? v : null);

    /// <inheritdoc />
    public Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        _values[key] = value;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        _values.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}

/// <summary>A PfC instance found on the local network (mDNS <c>_pfc._tcp</c>).</summary>
/// <param name="Name">Display name (the DNS-SD instance name).</param>
/// <param name="Host">Host name or address to connect to.</param>
/// <param name="Port">TCP port.</param>
public sealed record DiscoveredServer(string Name, string Host, int Port)
{
    /// <summary>Identity of the entry: one per host and port.</summary>
    public string Key => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Host}:{Port}");

    /// <summary>Address as typed in the manual entry field.</summary>
    public string Address => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Host}:{Port}");
}

/// <summary>Finds PfC instances on the local network. The platform implements it (Android NsdManager, iOS Bonjour).</summary>
public interface IServiceDiscovery : IDisposable
{
    /// <summary>The servers currently known.</summary>
    IReadOnlyList<DiscoveredServer> Servers { get; }

    /// <summary>Raised (on any thread) when <see cref="Servers"/> changed.</summary>
    event Action? Changed;

    /// <summary>Starts searching. Idempotent. Must not throw: discovery is best effort and manual entry always works.</summary>
    void StartSearching();

    /// <summary>Stops searching. Idempotent.</summary>
    void StopSearching();
}

/// <summary>Discovery that finds nothing (platforms without an implementation; manual address and QR still work).</summary>
public sealed class NullServiceDiscovery : IServiceDiscovery
{
    /// <inheritdoc />
    public IReadOnlyList<DiscoveredServer> Servers => [];

    /// <inheritdoc />
    public event Action? Changed
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public void StartSearching()
    {
    }

    /// <inheritdoc />
    public void StopSearching()
    {
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }
}

/// <summary>Short vibration feedback.</summary>
public interface IHaptics
{
    /// <summary>A command was acknowledged.</summary>
    void Success();

    /// <summary>A command failed or was not delivered.</summary>
    void Failure();
}

/// <summary>Keeps the screen on while connected.</summary>
public interface IKeepAwake
{
    /// <summary>Turns "screen stays on" on or off.</summary>
    void SetKeepAwake(bool keepOn);
}

/// <summary>Small non-secret preferences (backed by the platform preferences).</summary>
public interface ISettingsStore
{
    /// <summary>Reads a boolean preference.</summary>
    bool GetBool(string key, bool defaultValue);

    /// <summary>Writes a boolean preference.</summary>
    void SetBool(string key, bool value);
}

/// <summary>Volatile <see cref="ISettingsStore"/>.</summary>
public sealed class InMemorySettingsStore : ISettingsStore
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _values = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public bool GetBool(string key, bool defaultValue) => _values.TryGetValue(key, out bool v) ? v : defaultValue;

    /// <inheritdoc />
    public void SetBool(string key, bool value) => _values[key] = value;
}

/// <summary>Runs an action on the UI thread. View models use it so that bound properties change on the right thread.</summary>
public interface IUiDispatcher
{
    /// <summary>Runs <paramref name="action"/> on the UI thread (inline when already there).</summary>
    void Post(Action action);
}

/// <summary>Dispatcher that runs inline (tests).</summary>
public sealed class ImmediateDispatcher : IUiDispatcher
{
    /// <inheritdoc />
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        action();
    }
}

/// <summary>Name and platform of this device, as sent when pairing.</summary>
public sealed record DeviceIdentity(string Name, string Platform);
