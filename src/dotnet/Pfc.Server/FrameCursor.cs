// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Server;

/// <summary>
/// Per-connection bookkeeping of the last sequence number sent, deciding what a <see cref="StateFrame"/> turns into:
/// nothing for a duplicate (already covered by the connect snapshot), the normal message for the next seq, and a
/// snapshot after a gap (frames were dropped for a slow client). Used by the send loop only.
/// </summary>
internal sealed class FrameCursor
{
    /// <summary>Highest sequence number the client has been sent.</summary>
    public long LastSentSeq { get; private set; }

    /// <summary>Sets the position after the snapshot sent on connect.</summary>
    public void Reset(long seq) => LastSentSeq = seq;

    /// <summary>Returns the bytes to send for <paramref name="frame"/>, or null to skip it. Not for requested frames.</summary>
    public byte[]? Select(StateFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.IsRequest)
        {
            throw new ArgumentException("A requested snapshot goes through SelectRequested.", nameof(frame));
        }

        if (frame.Seq <= LastSentSeq)
        {
            return null;
        }

        byte[] payload = frame.Seq == LastSentSeq + 1 ? frame.Primary : frame.Snapshot;
        LastSentSeq = frame.Seq;
        return payload;
    }

    /// <summary>
    /// A snapshot the client asked for, built from the current state at send time: <paramref name="seq"/> is the state's
    /// sequence number. Never goes below <see cref="LastSentSeq"/> (the client would be rewound); null when it would.
    /// </summary>
    public byte[]? SelectRequested(long seq, Func<byte[]> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        if (seq < LastSentSeq)
        {
            return null;
        }

        LastSentSeq = seq;
        return build();
    }
}
