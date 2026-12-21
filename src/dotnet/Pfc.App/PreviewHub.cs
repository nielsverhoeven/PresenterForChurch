// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Engine.Client;

namespace Pfc.App;

/// <summary>The three preview pictures.</summary>
public enum PreviewKind
{
    /// <summary>What the audience sees (opaque).</summary>
    Audience,

    /// <summary>The stream output (alpha).</summary>
    Stream,

    /// <summary>The stage output.</summary>
    Stage,
}

/// <summary>Describes a copied preview frame.</summary>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="Stride">Bytes per row.</param>
/// <param name="FrameId">Monotonic id; the same id twice means the same picture.</param>
/// <param name="HasAlpha">True when the alpha channel is meaningful.</param>
public readonly record struct PreviewFrame(int Width, int Height, int Stride, long FrameId, bool HasAlpha);

/// <summary>Converts pixel formats.</summary>
public static class PixelConverter
{
    /// <summary>Straight-alpha BGRA → premultiplied BGRA (rounded, exact for alpha 0 and 255).</summary>
    public static void PremultiplyBgra(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> s = source.Slice(y * sourceStride, width * 4);
            Span<byte> d = destination.Slice(y * destinationStride, width * 4);
            for (int x = 0; x < s.Length; x += 4)
            {
                byte a = s[x + 3];
                if (a == 255)
                {
                    d[x] = s[x];
                    d[x + 1] = s[x + 1];
                    d[x + 2] = s[x + 2];
                    d[x + 3] = 255;
                }
                else if (a == 0)
                {
                    d[x] = 0;
                    d[x + 1] = 0;
                    d[x + 2] = 0;
                    d[x + 3] = 0;
                }
                else
                {
                    d[x] = (byte)((s[x] * a + 127) / 255);
                    d[x + 1] = (byte)((s[x + 1] * a + 127) / 255);
                    d[x + 2] = (byte)((s[x + 2] * a + 127) / 255);
                    d[x + 3] = a;
                }
            }
        }
    }
}

/// <summary>
/// Preview pictures for the operator UI: wraps the engine's preview rings and hands out premultiplied BGRA (the engine
/// writes straight alpha). Thread-safe, non-blocking, no I/O beyond reading shared memory.
/// </summary>
public sealed class PreviewHub : IDisposable
{
    private readonly Channel[] _channels;

    internal PreviewHub(PresentationOutputs? outputs)
    {
        _channels = outputs is null ? [] :
        [
            new Channel(outputs.OpenPreview(OutputPlan.Ids.PreviewAudience), false),
            new Channel(outputs.OpenPreview(OutputPlan.Ids.PreviewStream), true),
            new Channel(outputs.OpenPreview(OutputPlan.Ids.PreviewStage), false),
        ];
    }

    /// <summary>
    /// How long a preview has had no sign of life from the engine (its ring heartbeat did not change). Greater than
    /// <see cref="StaleAfter"/> = show "No signal". <see cref="TimeSpan.Zero"/> when previews do not exist at all.
    /// </summary>
    public TimeSpan SinceHeartbeat(PreviewKind kind)
    {
        if (_channels.Length == 0)
        {
            return TimeSpan.Zero;
        }

        Channel c = _channels[(int)kind];
        lock (c.Gate)
        {
            return c.Disposed ? TimeSpan.Zero : c.Feed.SinceHeartbeat;
        }
    }

    /// <summary>The heartbeat age after which the picture is no longer trusted (the ring is refreshed at least once per second).</summary>
    public static TimeSpan StaleAfter { get; } = TimeSpan.FromSeconds(2);

    /// <summary>The size of the frames of a profile, or false when it has none yet.</summary>
    public bool TryGetSize(PreviewKind kind, out int width, out int height)
    {
        if (_channels.Length == 0)
        {
            width = 0;
            height = 0;
            return false;
        }

        Channel c = _channels[(int)kind];
        lock (c.Gate)
        {
            c.Poll();
            width = c.Width;
            height = c.Height;
            return c.FrameId != 0;
        }
    }

    /// <summary>
    /// Copies the newest premultiplied BGRA frame into <paramref name="destination"/> when its id differs from
    /// <paramref name="afterFrameId"/>. False when there is no newer frame or the destination is too small.
    /// </summary>
    public bool TryCopyNewest(PreviewKind kind, long afterFrameId, Span<byte> destination, out PreviewFrame info)
    {
        info = default;
        if (_channels.Length == 0)
        {
            return false;
        }

        Channel c = _channels[(int)kind];
        lock (c.Gate)
        {
            c.Poll();
            info = default;
            if (c.FrameId == 0 || c.FrameId == afterFrameId || destination.Length < c.Pixels.Length)
            {
                return false;
            }

            c.Pixels.CopyTo(destination);
            info = new PreviewFrame(c.Width, c.Height, c.Width * 4, c.FrameId, c.HasAlpha);
            return true;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // The feeds are owned (and disposed) by PresentationOutputs. Take every channel's lock once: a UI tick that is
        // reading right now finishes first, and every later call finds the hub disposed and touches no ring.
        foreach (Channel c in _channels)
        {
            lock (c.Gate)
            {
                c.Disposed = true;
            }
        }
    }

    private sealed class Channel(PreviewFeed feed, bool hasAlpha)
    {
        private long _lastPoll;

        public PreviewFeed Feed => feed;

        public object Gate { get; } = new();

        public int Width { get; private set; }

        public int Height { get; private set; }

        public long FrameId { get; private set; }

        public bool HasAlpha { get; } = hasAlpha;

        public byte[] Pixels { get; private set; } = [];

        public bool Disposed { get; set; }

        public void Poll()
        {
            // The ring is written at most 10 times per second and the UI asks for size and pixels in the same
            // tick: look once per tick (not more often than every 30 ms).
            if (Disposed)
            {
                return;
            }

            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_lastPoll != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(_lastPoll, now) < TimeSpan.FromMilliseconds(30))
            {
                return;
            }

            _lastPoll = now;
            if (!feed.TryRead())
            {
                return;
            }

            if (Pixels.Length != feed.Width * feed.Height * 4)
            {
                Pixels = new byte[feed.Width * feed.Height * 4];
            }

            Width = feed.Width;
            Height = feed.Height;
            PixelConverter.PremultiplyBgra(feed.Pixels.Span, feed.Stride, Pixels, Width * 4, Width, Height);
            FrameId++;
        }
    }
}
