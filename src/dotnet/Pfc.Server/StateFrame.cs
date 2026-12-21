// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Server;

/// <summary>
/// One state change, serialised once for all connections. <see cref="Primary"/> is what a connection that has seen
/// <c>Seq - 1</c> receives (an <c>event</c>, a <c>service.changed</c>, or a <c>snapshot</c> when both the outline and the
/// live state changed). A connection that missed frames receives <see cref="Snapshot"/> instead.
/// A <see cref="IsRequest"/> frame carries no payload: the send loop builds a snapshot of the <i>current</i> state when it gets there.
/// </summary>
internal sealed class StateFrame
{
    public StateFrame(long seq, byte[] primary, Func<byte[]> snapshot)
    {
        Seq = seq;
        Primary = primary;
        _snapshot = new Lazy<byte[]>(snapshot, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    private StateFrame()
    {
        Primary = [];
        _snapshot = new Lazy<byte[]>(() => []);
        IsRequest = true;
    }

    private readonly Lazy<byte[]> _snapshot;

    /// <summary>A snapshot requested by the client (<c>snapshot.request</c>): built at send time, never skipped as a duplicate.</summary>
    public static StateFrame Requested() => new();

    /// <summary>The wire sequence number (<c>ShowState.Seq</c>); 0 for a requested snapshot.</summary>
    public long Seq { get; }

    /// <summary>The normal message for this change.</summary>
    public byte[] Primary { get; }

    /// <summary>A full snapshot of this state (built on first use).</summary>
    public byte[] Snapshot => _snapshot.Value;

    /// <summary>True for a requested snapshot (see <see cref="Requested"/>).</summary>
    public bool IsRequest { get; }
}
