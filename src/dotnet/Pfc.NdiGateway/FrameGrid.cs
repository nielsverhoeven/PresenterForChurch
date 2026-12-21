// SPDX-License-Identifier: GPL-3.0-only WITH LicenseRef-PfC-NDI-exception
namespace Pfc.NdiGateway;

/// <summary>The rational frame grid of schema/shm/v1.md §5, identical to <c>pfc_core::FrameRate</c>.</summary>
internal readonly record struct FrameGrid(int Num, int Den)
{
    public const long TicksPerSecond = 10_000_000;

    public long TimeOf(ulong n) => (long)((UInt128)n * (uint)Den * TicksPerSecond / (uint)Num);

    /// <summary>Largest n with TimeOf(n) &lt;= t: the exact inverse of <see cref="TimeOf"/>.</summary>
    public ulong IndexAt(long t) =>
        t < 0 ? 0 : (ulong)((((UInt128)(ulong)t + 1) * (uint)Num - 1) / ((UInt128)(uint)Den * TicksPerSecond));

    public long Period => (long)((UInt128)(uint)Den * TicksPerSecond / (uint)Num);
}

/// <summary>Time in 100 ns ticks since the Unix epoch (the NDI timecode unit) and a way to wait.</summary>
internal interface IGatewayClock
{
    long Now();
    void Wait(long ticks);
}

/// <summary>UTC anchored once to the monotonic <see cref="System.Diagnostics.Stopwatch"/>, like the engine's clock.</summary>
internal sealed class MonotonicUtcClock : IGatewayClock
{
    private readonly long _anchorUtc = DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks;
    private readonly long _anchorStopwatch = System.Diagnostics.Stopwatch.GetTimestamp();

    public long Now()
    {
        long elapsed = System.Diagnostics.Stopwatch.GetTimestamp() - _anchorStopwatch;
        return _anchorUtc + (long)((Int128)elapsed * FrameGrid.TicksPerSecond / System.Diagnostics.Stopwatch.Frequency);
    }

    public void Wait(long ticks)
    {
        // 1 ms polling (with timeBeginPeriod(1) on Windows, see Program). A slot event
        // from the engine replaces this after S1 (target architecture §2.3).
        if (ticks > 0)
            Thread.Sleep(1);
    }
}
