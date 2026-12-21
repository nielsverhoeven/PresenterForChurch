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

    /// <summary>Returns the bytes to send for <paramref name="frame"/>, or null to skip it.</summary>
    public byte[]? Select(StateFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.Force)
        {
            LastSentSeq = frame.Seq;
            return frame.Primary;
        }

        if (frame.Seq <= LastSentSeq)
        {
            return null;
        }

        byte[] payload = frame.Seq == LastSentSeq + 1 ? frame.Primary : frame.Snapshot;
        LastSentSeq = frame.Seq;
        return payload;
    }
}
