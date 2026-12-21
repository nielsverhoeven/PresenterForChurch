// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Interop.Shm;

/// <summary>
/// Reads the newest frame of a BGRA preview ring (schema/shm/v1.md §3) into a caller-provided buffer, for example the
/// pixel buffer of an Avalonia <c>WriteableBitmap</c>. It follows the claim protocol of §2 exactly like the gateway's
/// send loop: claim the newest slot, copy while it is claimed, release. The engine never writes a claimed slot, so
/// the copy cannot tear. The preview ring has exactly one reader; use one <see cref="PreviewReader"/> per ring.
/// </summary>
public sealed class PreviewReader : IDisposable
{
    private readonly ShmRing _ring;
    private ulong _lastSeq;

    private PreviewReader(ShmRing ring) => _ring = ring;

    /// <summary>Width in pixels (changes only when the ring is recreated; see <see cref="HeaderChanged"/>).</summary>
    public int Width => _ring.Layout.Width;

    /// <summary>Height in pixels.</summary>
    public int Height => _ring.Layout.Height;

    /// <summary>Bytes of one line of the BGRA frame.</summary>
    public int Stride => _ring.Layout.LineStride;

    /// <summary>Bytes of a whole frame (<see cref="Stride"/> × <see cref="Height"/>).</summary>
    public int FrameBytes => checked((int)_ring.Layout.FrameBytes);

    /// <summary>Sequence number of the last frame copied (0 = none yet).</summary>
    public ulong LastSeq => _lastSeq;

    /// <summary>Opens the ring. Throws <see cref="InvalidDataException"/> when it is not a BGRA ring.</summary>
    public static PreviewReader Open(string path)
    {
        ShmRing ring = ShmRing.Open(path);
        if (!ring.Layout.IsBgra)
        {
            ring.Dispose();
            throw new InvalidDataException("Not a BGRA preview ring.");
        }

        return new PreviewReader(ring);
    }

    /// <summary>Tries to open the ring; false while it does not exist yet or its header is not valid.</summary>
    public static bool TryOpen(string path, out PreviewReader? reader)
    {
        if (!File.Exists(path))
        {
            reader = null;
            return false;
        }

        try
        {
            reader = Open(path);
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            reader = null;
            return false;
        }
    }

    /// <summary>True when the engine recreated the ring with another geometry: dispose and reopen.</summary>
    public bool HeaderChanged() => _ring.HeaderChanged();

    /// <summary>
    /// Copies the newest frame into <paramref name="destination"/> if it is newer than the last one copied.
    /// The destination must hold at least <see cref="FrameBytes"/> bytes, laid out with <see cref="Stride"/> bytes per
    /// line; pixels are B, G, R, A with straight alpha.
    /// </summary>
    /// <returns>True when a new frame was copied.</returns>
    public bool TryCopyLatest(Span<byte> destination, out FrameInfo info)
    {
        if (destination.Length < FrameBytes)
        {
            throw new ArgumentException($"Destination holds {destination.Length} bytes, a frame needs {FrameBytes}.", nameof(destination));
        }

        if (!_ring.TryClaim(_lastSeq, out ClaimedFrame frame))
        {
            info = default;
            return false;
        }

        try
        {
            _ring.SlotSpan(frame.Slot).CopyTo(destination);
        }
        finally
        {
            _ring.Consumed((DateTime.UtcNow - DateTime.UnixEpoch).Ticks);
        }

        _lastSeq = frame.Info.Seq;
        info = frame.Info;
        return true;
    }

    /// <summary>Engine heartbeat (engine clock, 100 ns units) of the last published frame; 0 before the first.</summary>
    public long EngineHeartbeat => _ring.EngineHeartbeat;

    /// <inheritdoc />
    public void Dispose()
    {
        _ring.Consumed((DateTime.UtcNow - DateTime.UnixEpoch).Ticks);
        _ring.Dispose();
    }
}
