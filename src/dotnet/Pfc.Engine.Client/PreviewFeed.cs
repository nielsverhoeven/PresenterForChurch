// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Interop.Shm;

namespace Pfc.Engine.Client;

/// <summary>
/// A preview ring that survives engine restarts: it opens the ring when it appears and reopens it when the engine
/// recreates it. Call <see cref="TryRead"/> from a UI timer (the ring is written at most 10 times per second) and copy
/// the pixels into a <c>WriteableBitmap</c> when it returns true. Not thread-safe: use it from one thread.
/// </summary>
public sealed class PreviewFeed : IDisposable
{
    private readonly string _path;
    private PreviewReader? _reader;
    private byte[] _buffer = [];

    /// <summary>Creates a feed for a ring file (<see cref="PreviewTarget.RingPath"/>).</summary>
    public PreviewFeed(string ringPath) => _path = ringPath ?? throw new ArgumentNullException(nameof(ringPath));

    /// <summary>Width of the last frame (0 before the first).</summary>
    public int Width { get; private set; }

    /// <summary>Height of the last frame.</summary>
    public int Height { get; private set; }

    /// <summary>Bytes per line (BGRA, <c>Width × 4</c>).</summary>
    public int Stride { get; private set; }

    /// <summary>The pixels of the last frame: B, G, R, A, straight alpha, <see cref="Stride"/> bytes per line. Valid until the next <see cref="TryRead"/>.</summary>
    public ReadOnlyMemory<byte> Pixels => _buffer;

    /// <summary>Engine heartbeat of the last frame, for a "frozen" indicator (0 = none yet).</summary>
    public long EngineHeartbeat => _reader?.EngineHeartbeat ?? 0;

    /// <summary>Reads the newest frame if it is new. Returns false when nothing new is available (or the ring is not there yet).</summary>
    public bool TryRead()
    {
        if (_reader is { } r && r.HeaderChanged())
        {
            r.Dispose();
            _reader = null;
        }

        if (_reader is null)
        {
            if (!PreviewReader.TryOpen(_path, out _reader) || _reader is null)
            {
                return false;
            }
        }

        if (_buffer.Length != _reader.FrameBytes)
        {
            _buffer = new byte[_reader.FrameBytes];
        }

        if (!_reader.TryCopyLatest(_buffer, out _))
        {
            return false;
        }

        Width = _reader.Width;
        Height = _reader.Height;
        Stride = _reader.Stride;
        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _reader?.Dispose();
        _reader = null;
    }
}
