// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Server;

/// <summary>
/// One state change, serialised once for all connections. <see cref="Primary"/> is what a connection that has seen
/// <c>Seq - 1</c> receives (an <c>event</c>, a <c>service.changed</c>, or a <c>snapshot</c> when both the outline and the
/// live state changed). A connection that missed frames receives <see cref="Snapshot"/> instead.
/// </summary>
internal sealed class StateFrame
{
    public StateFrame(long seq, byte[] primary, Func<byte[]> snapshot, bool force = false)
    {
        Seq = seq;
        Primary = primary;
        _snapshot = new Lazy<byte[]>(snapshot, LazyThreadSafetyMode.ExecutionAndPublication);
        Force = force;
    }

    private readonly Lazy<byte[]> _snapshot;

    /// <summary>The wire sequence number (<c>ShowState.Seq</c>).</summary>
    public long Seq { get; }

    /// <summary>The normal message for this change.</summary>
    public byte[] Primary { get; }

    /// <summary>A full snapshot of this state (built on first use).</summary>
    public byte[] Snapshot => _snapshot.Value;

    /// <summary>A requested snapshot: always delivered, never skipped as a duplicate.</summary>
    public bool Force { get; }
}
