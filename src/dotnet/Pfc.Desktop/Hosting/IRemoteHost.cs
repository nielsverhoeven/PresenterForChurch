// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;

namespace Pfc.Desktop.Hosting;

/// <summary>A running pairing: the code the user types or scans.</summary>
/// <param name="Code">Six digits.</param>
/// <param name="ExpiresAt">When the code stops working.</param>
/// <param name="QrPayload">The URI to encode in the QR code.</param>
public sealed record PairingOffer(string Code, DateTimeOffset ExpiresAt, string QrPayload);

/// <summary>A remote device that is connected right now.</summary>
public sealed record ConnectedClient(string DeviceId, string Name, RemoteRole Role, DateTimeOffset ConnectedAt);

/// <summary>The remote-control server as the operator UI needs it.</summary>
public interface IRemoteHost
{
    /// <summary>Starts a pairing (replacing a running one) for a device that will get <paramref name="role"/>.</summary>
    Task<PairingOffer> BeginPairingAsync(RemoteRole role, CancellationToken cancellationToken = default);

    /// <summary>Cancels the running pairing, if any.</summary>
    Task CancelPairingAsync(CancellationToken cancellationToken = default);

    /// <summary>All paired devices, including revoked ones.</summary>
    Task<IReadOnlyList<RemoteDevice>> GetPairedDevicesAsync(CancellationToken cancellationToken = default);

    /// <summary>Revokes a device (and disconnects it); returns false for an unknown id.</summary>
    Task<bool> RevokeAsync(string deviceId, CancellationToken cancellationToken = default);

    /// <summary>Devices connected right now. Replaced as a whole; never null.</summary>
    IReadOnlyList<ConnectedClient> ConnectedClients { get; }

    /// <summary>Raised (from any thread) when clients connect or disconnect, a pairing completes or a device is revoked.</summary>
    event Action? Changed;
}
