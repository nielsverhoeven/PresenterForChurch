// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Contracts;

namespace Pfc.Remote.Core;

/// <summary>Where the connection to PfC stands.</summary>
public enum ConnectionStatus
{
    /// <summary>Not started (or stopped, for example while the app is in the background).</summary>
    Disconnected,

    /// <summary>No pairing yet.</summary>
    NotPaired,

    /// <summary>The first connection attempt, before the first snapshot.</summary>
    Connecting,

    /// <summary>Connected and in sync: a snapshot was received and events are being applied.</summary>
    Connected,

    /// <summary>The connection was lost (or is being re-established); the last known state is shown but nothing can be sent.</summary>
    Reconnecting,

    /// <summary>The app and PfC speak different protocol versions. Final until one of them is updated.</summary>
    UnsupportedVersion,

    /// <summary>The device was revoked or is unknown to the server. Final: pair again.</summary>
    Revoked,

    /// <summary>The server does not know this device's token (for example its list of devices was reset). The pairing is kept until the user decides: pair again.</summary>
    Unauthorized,

    /// <summary>The server presented a certificate that does not match the pin. Final until the user retries or pairs again.</summary>
    CertificateRejected,
}

/// <summary>Which side is older when the protocol versions differ.</summary>
public enum VersionDirection
{
    /// <summary>The server did not say which version it speaks.</summary>
    Unknown,

    /// <summary>PfC is older than this app.</summary>
    ServerOlder,

    /// <summary>PfC is newer than this app: update the app.</summary>
    ServerNewer,
}

/// <summary>Details of an <see cref="ConnectionStatus.UnsupportedVersion"/>.</summary>
public sealed record VersionProblem(int? ServerVersion, int ClientVersion)
{
    /// <summary>Which side needs the update.</summary>
    public VersionDirection Direction => ServerVersion is null
        ? VersionDirection.Unknown
        : ServerVersion < ClientVersion ? VersionDirection.ServerOlder : VersionDirection.ServerNewer;
}

/// <summary>Everything the UI shows, as one immutable value. Produced by <see cref="RemoteStateReducer"/> and <see cref="RemoteConnection"/>.</summary>
public sealed record RemoteState
{
    /// <summary>The state before anything happened.</summary>
    public static RemoteState Initial { get; } = new();

    /// <summary>Connection status.</summary>
    public ConnectionStatus Status { get; init; } = ConnectionStatus.Disconnected;

    /// <summary>Sequence number of the show state this value is based on (the wire <c>seq</c>); the <c>expectedSeq</c> of the next command.</summary>
    public long Seq { get; init; }

    /// <summary>True once a snapshot of the current connection was applied.</summary>
    public bool Synced { get; init; }

    /// <summary>True after a gap was detected: events are ignored until the requested snapshot arrives.</summary>
    public bool AwaitingSnapshot { get; init; }

    /// <summary>The service outline, as last received.</summary>
    public ServiceOutline? Service { get; init; }

    /// <summary>The live state, as last received.</summary>
    public LiveState? Live { get; init; }

    /// <summary>Everyone connected to the server, including this device.</summary>
    public IReadOnlyList<ConnectedClient> Clients { get; init; } = [];

    /// <summary>Role of this device, from <c>welcome</c>.</summary>
    public string? Role { get; init; }

    /// <summary>Name of the PfC instance, from <c>welcome</c>.</summary>
    public string? ServerName { get; init; }

    /// <summary>Id of this device, from <c>welcome</c>.</summary>
    public string? DeviceId { get; init; }

    /// <summary>Last measured ping round trip in milliseconds.</summary>
    public int? LatencyMs { get; init; }

    /// <summary>Set with <see cref="ConnectionStatus.UnsupportedVersion"/>.</summary>
    public VersionProblem? Version { get; init; }

    /// <summary>True when the status is <see cref="ConnectionStatus.Connected"/> and the role may navigate.</summary>
    public bool CanControl => Status == ConnectionStatus.Connected && Synced && Role is Roles.Remote or Roles.Operator;

    /// <summary>True when the role is read-only (<see cref="Roles.StageViewer"/>).</summary>
    public bool IsReadOnly => Role == Roles.StageViewer;
}

/// <summary>Output of <see cref="RemoteStateReducer.Apply"/>.</summary>
/// <param name="State">The new state (the same instance when nothing changed).</param>
/// <param name="NeedSnapshot">The caller must send <c>snapshot.request</c>.</param>
public readonly record struct ReduceResult(RemoteState State, bool NeedSnapshot);

/// <summary>
/// The pure rules for applying server messages: snapshots replace everything, events and outline changes are applied in
/// sequence order only, duplicates and old messages are ignored, and a gap switches to "wait for a snapshot".
/// </summary>
public static class RemoteStateReducer
{
    /// <summary>Applies one server message.</summary>
    public static ReduceResult Apply(RemoteState state, ServerMessage message)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(message);
        switch (message)
        {
            case WelcomeMessage w:
                return new ReduceResult(state with { Role = w.Role, ServerName = w.ServerName, DeviceId = w.DeviceId }, false);

            case SnapshotMessage s:
                // A snapshot older than what we already have is a late duplicate, unless we asked for one.
                if (state.Synced && !state.AwaitingSnapshot && s.Seq < state.Seq)
                {
                    return new ReduceResult(state, false);
                }

                return new ReduceResult(state with
                {
                    Status = ConnectionStatus.Connected,
                    Seq = s.Seq,
                    Synced = true,
                    AwaitingSnapshot = false,
                    Service = s.Service,
                    Live = s.State,
                }, false);

            case EventMessage e:
                return Sequenced(state, e.Seq, state with { Seq = e.Seq, Live = e.State });

            case ServiceChangedMessage c:
                return Sequenced(state, c.Seq, state with { Seq = c.Seq, Service = c.Service });

            case ClientsMessage k:
                return new ReduceResult(state with { Clients = k.Connected }, false);

            default:
                return new ReduceResult(state, false);
        }
    }

    private static ReduceResult Sequenced(RemoteState state, long seq, RemoteState next)
    {
        if (!state.Synced || state.AwaitingSnapshot)
        {
            return new ReduceResult(state, false); // the snapshot we are waiting for covers this
        }

        if (seq <= state.Seq)
        {
            return new ReduceResult(state, false); // duplicate or old
        }

        if (seq == state.Seq + 1)
        {
            return new ReduceResult(next, false);
        }

        return new ReduceResult(state with { AwaitingSnapshot = true }, true); // gap: something was missed
    }
}
