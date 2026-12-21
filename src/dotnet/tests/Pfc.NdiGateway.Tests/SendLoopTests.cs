// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Interop.Shm;

namespace Pfc.NdiGateway.Tests;

public class SendLoopTests
{
    private static readonly FrameGrid Grid60 = new(60, 1);
    private const ulong N0 = 106_000_000_000; // a realistic grid index (≈ 2026 at 60 fps)

    [Fact]
    public void Sends_new_frames_from_shared_memory_with_the_engine_timecode()
    {
        using var tr = new TestRing();
        using var ring = ShmRing.Open(tr.Path);
        var sink = new RecordingSink();
        var clock = new FakeClock(Grid60.TimeOf(N0));
        var loop = new SendLoop(ring, sink, clock);

        Assert.Equal(StepResult.Idle, loop.Step());
        tr.Publish(0, 0xA0, Grid60.TimeOf(N0), N0);
        Assert.Equal(StepResult.SentNew, loop.Step());
        Assert.Equal(StepResult.Idle, loop.Step()); // nothing new, not yet a stall

        var s = Assert.Single(sink.Sent);
        Assert.Equal(Grid60.TimeOf(N0), s.Timecode);
        Assert.Equal(0xA0, s.FirstByte);
        Assert.Equal(ring.SlotPointer(0), s.Data); // zero copy: straight from the slot
        Assert.Equal(64, s.Width);
        Assert.Equal(RingLayout.FourCCUyva, s.FourCC);
        Assert.Equal(128, s.Stride);
        // In flight = slot 0, nothing claimed.
        Assert.Equal(0xFFFF_FFFF_0000_0000UL, tr.ReaderSlots);
    }

    [Fact]
    public void Stall_repeats_the_last_frame_on_the_grid_and_the_engine_takes_over_again()
    {
        using var tr = new TestRing();
        using var ring = ShmRing.Open(tr.Path);
        var sink = new RecordingSink();
        long t0 = Grid60.TimeOf(N0);
        var clock = new FakeClock(t0 + 30_000);
        var loop = new SendLoop(ring, sink, clock);

        tr.Publish(1, 0xB1, t0, N0);
        Assert.Equal(StepResult.SentNew, loop.Step());

        // 1.4 periods later: still waiting.
        clock.Time += Grid60.Period * 14 / 10;
        Assert.Equal(StepResult.Idle, loop.Step());
        // 1.6 periods: first repeat, on the current grid index, same buffer.
        clock.Time += Grid60.Period * 2 / 10;
        Assert.Equal(StepResult.Repeated, loop.Step());
        Assert.Equal(StepResult.Idle, loop.Step());
        // Then once per period, on the grid.
        for (int i = 0; i < 5; i++)
        {
            clock.Time += Grid60.Period + 1;
            Assert.Equal(StepResult.Repeated, loop.Step());
        }
        Assert.Equal(7, sink.Sent.Count);
        Assert.All(sink.Sent, s => Assert.Equal(0xB1, s.FirstByte));
        Assert.All(sink.Sent, s => Assert.Equal(ring.SlotPointer(1), s.Data));
        var tcs = sink.Sent.Select(s => s.Timecode).ToList();
        for (int i = 1; i < tcs.Count; i++)
        {
            Assert.True(tcs[i] > tcs[i - 1]);
            Assert.Equal(tcs[i], Grid60.TimeOf(Grid60.IndexAt(tcs[i]))); // on the grid
        }
        Assert.Equal(1, loop.TotalNew);
        Assert.Equal(6, loop.TotalRepeats);

        // The engine restarts and continues its grid: new frame, timecode keeps increasing.
        ulong n = Grid60.IndexAt(clock.Time);
        tr.Publish(2, 0xC2, Grid60.TimeOf(n), n);
        Assert.Equal(StepResult.SentNew, loop.Step());
        Assert.True(sink.Sent[^1].Timecode > tcs[^1]);
        Assert.Equal(0xC2, sink.Sent[^1].FirstByte);
    }

    [Fact]
    public void An_engine_that_comes_back_keeps_its_own_timecodes()
    {
        using var tr = new TestRing();
        using var ring = ShmRing.Open(tr.Path);
        var sink = new RecordingSink();
        long work = 40_000; // the engine publishes 4 ms after each deadline
        var clock = new FakeClock(Grid60.TimeOf(N0) + work);
        var loop = new SendLoop(ring, sink, clock);
        tr.Publish(0, 1, Grid60.TimeOf(N0), N0);
        loop.Step();
        // Engine away for ~10 frames; the gateway polls every 1 ms and repeats.
        ulong back = N0 + 10;
        while (clock.Time < Grid60.TimeOf(back) + work)
        {
            loop.Step();
            clock.Time += 10_000;
        }
        Assert.True(loop.TotalRepeats >= 8, $"repeats={loop.TotalRepeats}");
        int slot = 1;
        for (ulong n = back; n < back + 20; n++)
        {
            clock.Time = Grid60.TimeOf(n) + work;
            tr.Publish(slot, 2, Grid60.TimeOf(n), n);
            slot = slot == 1 ? 2 : 1;
            Assert.Equal(StepResult.SentNew, loop.Step());
            Assert.Equal(Grid60.TimeOf(n), sink.Sent[^1].Timecode);
        }
        Assert.Equal(0, loop.Stats.TimecodeAdjusted);
        var tcs = sink.Sent.Select(s => s.Timecode).ToList();
        Assert.Equal(tcs.Distinct().Count(), tcs.Count);
        Assert.True(tcs.Zip(tcs.Skip(1)).All(p => p.Second > p.First));
    }

    [Fact]
    public void Timecode_never_goes_back_when_a_restarted_engine_reuses_a_grid_index()
    {
        using var tr = new TestRing();
        using var ring = ShmRing.Open(tr.Path);
        var sink = new RecordingSink();
        var clock = new FakeClock(Grid60.TimeOf(N0));
        var loop = new SendLoop(ring, sink, clock);
        tr.Publish(0, 1, Grid60.TimeOf(N0 + 5), N0 + 5);
        loop.Step();
        tr.Publish(1, 2, Grid60.TimeOf(N0 + 5), N0 + 5); // same index again
        loop.Step();
        Assert.Equal(Grid60.TimeOf(N0 + 5) + 1, sink.Sent[1].Timecode);
        Assert.Equal(1, loop.Stats.TimecodeAdjusted);
    }

    [Fact]
    public void A_late_first_frame_after_a_restart_does_not_shift_all_later_timecodes()
    {
        using var tr = new TestRing();
        using var ring = ShmRing.Open(tr.Path);
        var sink = new RecordingSink();
        var clock = new FakeClock(Grid60.TimeOf(N0) + 30_000);
        var loop = new SendLoop(ring, sink, clock);
        tr.Publish(0, 1, Grid60.TimeOf(N0), N0);
        loop.Step();
        // Engine away; repeats run up to and including index N0 + 20.
        while (loop.TotalRepeats < 20)
        {
            clock.Time += 10_000;
            loop.Step();
        }
        Assert.Equal(Grid60.TimeOf(N0 + 20), sink.Sent[^1].Timecode);
        // The restarted engine's first frames arrive late and carry indices the repeats already used.
        int slot = 1;
        for (ulong n = N0 + 19; n < N0 + 40; n++)
        {
            clock.Time = Grid60.TimeOf(n) + 30_000;
            tr.Publish(slot, 2, Grid60.TimeOf(n), n);
            slot = slot == 1 ? 2 : 1;
            Assert.Equal(StepResult.SentNew, loop.Step());
        }
        Assert.Equal(2, loop.Stats.TimecodeAdjusted); // N0+19 and N0+20 only
        Assert.Equal(Grid60.TimeOf(N0 + 39), sink.Sent[^1].Timecode); // back on the engine's grid
        var tcs = sink.Sent.Select(s => s.Timecode).ToList();
        Assert.True(tcs.Zip(tcs.Skip(1)).All(p => p.Second > p.First));
    }

    [Fact]
    public void Counts_frames_dropped_between_engine_and_gateway()
    {
        using var tr = new TestRing();
        using var ring = ShmRing.Open(tr.Path);
        var loop = new SendLoop(ring, new RecordingSink(), new FakeClock(0));
        tr.Publish(0, 1, 0, 1, seq: 10);
        loop.Step();
        tr.Publish(1, 1, 0, 2, seq: 13);
        loop.Step();
        Assert.Equal(2, loop.TotalDropped);
    }

    [Fact]
    public void Without_receivers_the_last_frame_is_repeated_once_per_second_and_at_full_rate_again_when_one_connects()
    {
        using var tr = new TestRing();
        using var ring = ShmRing.Open(tr.Path);
        var sink = new RecordingSink { Receivers = 0 };
        var clock = new FakeClock(Grid60.TimeOf(N0));
        var loop = new SendLoop(ring, sink, clock);
        loop.UpdateReceivers();
        tr.Publish(0, 0xA1, Grid60.TimeOf(N0), N0);
        Assert.Equal(StepResult.SentNew, loop.Step());

        // Three seconds without a receiver, polled every millisecond: about one repeat per second.
        long end = clock.Time + (3 * FrameGrid.TicksPerSecond);
        while (clock.Time < end)
        {
            loop.Step();
            clock.Time += 10_000;
        }

        Assert.InRange(loop.TotalRepeats, 2, 3);
        var idle = sink.Sent.Select(s => s.Timecode).ToList();
        for (int i = 1; i < idle.Count; i++)
        {
            Assert.True(idle[i] > idle[i - 1]);
        }

        // A receiver connects: every period gets its repeat again, with increasing timecodes on the grid.
        sink.Receivers = 1;
        loop.UpdateReceivers();
        long before = loop.TotalRepeats;
        end = clock.Time + (FrameGrid.TicksPerSecond / 2);
        while (clock.Time < end)
        {
            loop.Step();
            clock.Time += 10_000;
        }

        Assert.InRange(loop.TotalRepeats - before, 28, 31);
        var all = sink.Sent.Select(s => s.Timecode).ToList();
        for (int i = 1; i < all.Count; i++)
        {
            Assert.True(all[i] > all[i - 1]);
        }
    }

    [Fact]
    public void Writes_the_receiver_count_into_the_header()
    {
        using var tr = new TestRing();
        using var ring = ShmRing.Open(tr.Path);
        var sink = new RecordingSink { Receivers = 3 };
        new SendLoop(ring, sink, new FakeClock(0)).UpdateReceivers();
        Assert.Equal(3u, tr.Receivers);
    }

    [Fact]
    public void Run_stops_on_cancellation_and_logs_statistics()
    {
        using var tr = new TestRing();
        using var ring = ShmRing.Open(tr.Path);
        tr.Publish(0, 1, 0, 1);
        var loop = new SendLoop(ring, new RecordingSink(), new MonotonicUtcClock());
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1300));
        var lines = new List<string>();
        loop.Run(TimeSpan.FromSeconds(1), lines.Add, cts.Token);
        Assert.Contains(lines, l => l.StartsWith("stats: new=", StringComparison.Ordinal));
        Assert.True(loop.TotalRepeats > 30, $"repeats={loop.TotalRepeats}"); // ≈ 60/s on stall
    }
}
