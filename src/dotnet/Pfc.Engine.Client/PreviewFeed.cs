// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Pfc.Interop.Shm;

namespace Pfc.Engine.Client;

/// <summary>
/// A preview ring that survives engine restarts: it opens the ring when it appears and reopens it when the engine
/// recreates it. Call <see cref="TryRead"/> from a UI timer (the ring is written at most 10 times per second) and copy
/// the pixels into a <c>WriteableBitmap</c> when it returns true. Thread-safe: <see cref="Dispose"/> waits for a read in progress, and a disposed feed reads nothing.
/// </summary>
public sealed class PreviewFeed : IDisposable
{
    /// <summary>A missing or unreadable ring is looked for at most this often.</summary>
    public static readonly TimeSpan ReopenInterval = TimeSpan.FromSeconds(1);

    private readonly string _path;
    private readonly object _sync = new();
    private bool _disposed;
    private PreviewReader? _reader;
    private byte[] _buffer = [];
    private long _nextOpenAttempt;
    private long _lastBeat;
    private long _beatChangedAt = Stopwatch.GetTimestamp();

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
    public long EngineHeartbeat
    {
        get
        {
            lock (_sync)
            {
                return _reader?.EngineHeartbeat ?? 0;
            }
        }
    }

    /// <summary>
    /// How long the engine's heartbeat has not changed (it changes at least once per second while the engine runs, also
    /// for a still picture). Measured with the local clock, since this feed was created or last saw it change. A large
    /// value means "no signal": the engine is stopped, hung or not started.
    /// </summary>
    public TimeSpan SinceHeartbeat
    {
        get
        {
            long beat = EngineHeartbeat;
            if (beat != _lastBeat)
            {
                _lastBeat = beat;
                _beatChangedAt = Stopwatch.GetTimestamp();
            }

            return Stopwatch.GetElapsedTime(_beatChangedAt);
        }
    }

    /// <summary>
    /// Reads the newest frame if it is new. Returns false when nothing new is available (or the ring is not there yet).
    /// A missing ring is looked for once per <see cref="ReopenInterval"/>, after a cheap <c>File.Exists</c>; the hot path
    /// throws nothing.
    /// </summary>
    public bool TryRead()
    {
        lock (_sync)
        {
            return !_disposed && TryReadLocked();
        }
    }

    private bool TryReadLocked()
    {
        if (_reader is { } r && r.HeaderChanged())
        {
            r.Dispose();
            _reader = null;
        }

        if (_reader is null)
        {
            long now = Stopwatch.GetTimestamp();
            if (now < _nextOpenAttempt)
            {
                return false;
            }

            _nextOpenAttempt = now + (long)(ReopenInterval.TotalSeconds * Stopwatch.Frequency);
            if (!File.Exists(_path) || !PreviewReader.TryOpen(_path, out _reader) || _reader is null)
            {
                _reader = null;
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
        // Under the same lock as TryRead: a UI tick that is reading right now finishes before the ring is unmapped,
        // and later ticks see a disposed feed (they read nothing).
        lock (_sync)
        {
            _disposed = true;
            _reader?.Dispose();
            _reader = null;
        }
    }
}
