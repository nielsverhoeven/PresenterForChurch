// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Server;

/// <summary>A paired device as the server sees it. The token is never part of it.</summary>
public sealed record PairedDevice(
    string Id,
    string Name,
    string Role,
    string Platform,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastSeenAt,
    DateTimeOffset? RevokedAt)
{
    /// <summary>True while the device may connect.</summary>
    public bool IsActive => RevokedAt is null;
}

/// <summary>Persistence of paired devices. Implementations store only a hash of the token (SHA-256, lower-case hex).</summary>
public interface IRemoteDeviceStore
{
    /// <summary>Stores a new device together with its token (store the hash only).</summary>
    ValueTask AddAsync(PairedDevice device, string token, CancellationToken cancellationToken = default);

    /// <summary>Finds the device that owns <paramref name="token"/>, including revoked ones; null when unknown.</summary>
    ValueTask<PairedDevice?> FindByTokenAsync(string token, CancellationToken cancellationToken = default);

    /// <summary>All devices, newest first.</summary>
    ValueTask<IReadOnlyList<PairedDevice>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Marks the device as revoked. False when unknown or already revoked.</summary>
    ValueTask<bool> RevokeAsync(string deviceId, DateTimeOffset at, CancellationToken cancellationToken = default);

    /// <summary>Records the last time the device connected.</summary>
    ValueTask TouchAsync(string deviceId, DateTimeOffset at, CancellationToken cancellationToken = default);
}

/// <summary>Volatile store for tests and the simulator.</summary>
public sealed class InMemoryRemoteDeviceStore : IRemoteDeviceStore
{
    private readonly object _gate = new();
    private readonly List<PairedDevice> _devices = [];
    private readonly Dictionary<string, string> _hashToId = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public ValueTask AddAsync(PairedDevice device, string token, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        lock (_gate)
        {
            _devices.Add(device);
            _hashToId[RemoteDeviceRepository.HashToken(token)] = device.Id;
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<PairedDevice?> FindByTokenAsync(string token, CancellationToken cancellationToken = default)
    {
        string hash = RemoteDeviceRepository.HashToken(token);
        lock (_gate)
        {
            PairedDevice? found = _hashToId.TryGetValue(hash, out string? id) ? _devices.Find(d => d.Id == id) : null;
            return ValueTask.FromResult(found);
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PairedDevice>> ListAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<PairedDevice>>(_devices.OrderByDescending(d => d.CreatedAt).ToArray());
        }
    }

    /// <inheritdoc />
    public ValueTask<bool> RevokeAsync(string deviceId, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            int i = _devices.FindIndex(d => d.Id == deviceId && d.IsActive);
            if (i < 0)
            {
                return ValueTask.FromResult(false);
            }

            _devices[i] = _devices[i] with { RevokedAt = at };
            return ValueTask.FromResult(true);
        }
    }

    /// <inheritdoc />
    public ValueTask TouchAsync(string deviceId, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            int i = _devices.FindIndex(d => d.Id == deviceId);
            if (i >= 0)
            {
                _devices[i] = _devices[i] with { LastSeenAt = at };
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>Adapter over <see cref="RemoteDeviceRepository"/> of <c>Pfc.Storage</c> (SQLite).</summary>
/// <remarks>The storage schema has no platform column; the platform is kept for the session only and reads back as "other".</remarks>
public sealed class StorageRemoteDeviceStore : IRemoteDeviceStore
{
    private readonly RemoteDeviceRepository _repo;

    /// <summary>Creates the adapter.</summary>
    public StorageRemoteDeviceStore(RemoteDeviceRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        _repo = repository;
    }

    /// <inheritdoc />
    public async ValueTask AddAsync(PairedDevice device, string token, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        var record = new RemoteDevice(device.Id, device.Name, ToRole(device.Role), RemoteDeviceRepository.HashToken(token),
            device.CreatedAt, device.LastSeenAt, device.RevokedAt);
        await _repo.AddAsync(record, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<PairedDevice?> FindByTokenAsync(string token, CancellationToken cancellationToken = default) =>
        FromRecord(await _repo.FindByTokenAsync(token, cancellationToken).ConfigureAwait(false));

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<PairedDevice>> ListAsync(CancellationToken cancellationToken = default) =>
        (await _repo.ListAsync(cancellationToken).ConfigureAwait(false)).Select(d => FromRecord(d)!).ToArray();

    /// <inheritdoc />
    public async ValueTask<bool> RevokeAsync(string deviceId, DateTimeOffset at, CancellationToken cancellationToken = default) =>
        await _repo.RevokeAsync(deviceId, at, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask TouchAsync(string deviceId, DateTimeOffset at, CancellationToken cancellationToken = default) =>
        await _repo.TouchAsync(deviceId, at, cancellationToken).ConfigureAwait(false);

    private static PairedDevice? FromRecord(RemoteDevice? d) =>
        d is null ? null : new PairedDevice(d.Id, d.Name, ToWire(d.Role), Contracts.Platforms.Other, d.CreatedAt, d.LastSeenAt, d.RevokedAt);

    private static RemoteRole ToRole(string role) => role switch
    {
        Contracts.Roles.Operator => RemoteRole.Operator,
        Contracts.Roles.StageViewer => RemoteRole.StageViewer,
        _ => RemoteRole.Remote,
    };

    private static string ToWire(RemoteRole role) => role switch
    {
        RemoteRole.Operator => Contracts.Roles.Operator,
        RemoteRole.StageViewer => Contracts.Roles.StageViewer,
        _ => Contracts.Roles.Remote,
    };
}
