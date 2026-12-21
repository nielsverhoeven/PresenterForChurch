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

/// <summary>A new device that waits for the operator's decision (it has proven that it knows the code).</summary>
/// <param name="DeviceName">Name the device gave itself.</param>
/// <param name="Platform">"android" or "ios".</param>
/// <param name="Role">The role it would get.</param>
/// <param name="ExpiresAt">When the request is denied automatically.</param>
/// <param name="RemoteAddress">Where the request came from. The operator should recognise it (the phone's address).</param>
/// <param name="CheckCode">The short authentication string ("123 456"). The operator allows only if the phone shows the same.</param>
/// <param name="RequestsForCode">How many pairing requests were made for this code; more than one means another device tried it too.</param>
public sealed record PairingRequestInfo(string DeviceName, string Platform, string Role, DateTimeOffset ExpiresAt,
    string RemoteAddress = "", string CheckCode = "", int RequestsForCode = 1);

/// <summary>Pairing activity of one address: someone who tries again and again is shown to the operator.</summary>
public sealed record RemotePairingAttempt(string Address, int Requests, int WrongCodes, bool Blocked);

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

    /// <summary>The device that waits for the operator's confirmation, or null. Changes raise <see cref="Changed"/>.</summary>
    PairingRequestInfo? PendingPairing => null;

    /// <summary>Answers <see cref="PendingPairing"/>: true lets the device pair, false (or no answer in time) refuses it.</summary>
    void RespondToPairing(bool allow)
    {
    }

    /// <summary>Recent pairing attempts per address (requests, wrong codes, blocked), most recent first. Changes raise <see cref="Changed"/>.</summary>
    IReadOnlyList<RemotePairingAttempt> PairingAttempts => [];

    /// <summary>Why the remote server does not run (no network, port in use ...), or null when it runs or is off on purpose.</summary>
    string? StatusMessage => null;

    /// <summary>The address and port the server listens on ("192.0.2.10:47800"), or null.</summary>
    string? ListeningOn => null;

    /// <summary>Raised (from any thread) when clients connect or disconnect, a pairing completes or a device is revoked.</summary>
    event Action? Changed;
}
