// SPDX-License-Identifier: GPL-3.0-only WITH LicenseRef-PfC-NDI-exception
using Pfc.Interop.Ndi;
using Pfc.Interop.Shm;

namespace Pfc.NdiGateway;

/// <summary>What one iteration of the loop did.</summary>
internal enum StepResult
{
    Idle,
    SentNew,
    Repeated,
}

/// <summary>Counters and timings of one statistics window.</summary>
internal sealed class SendStats
{
    public long New, Repeats, Dropped, TimecodeAdjusted;
    public readonly List<long> EngineToSend = new(1024);   // publish → send call, ticks
    public readonly List<long> SendCall = new(1024);       // duration of the send call, ticks

    public string Format(int receivers, ulong ringFull)
    {
        return $"stats: new={New} repeats={Repeats} dropped={Dropped} tc_adjusted={TimecodeAdjusted} " +
               $"engine_to_send_us p50={Pct(EngineToSend, 0.5):F0} p99={Pct(EngineToSend, 0.99):F0} " +
               $"send_call_us p50={Pct(SendCall, 0.5):F0} p99={Pct(SendCall, 0.99):F0} " +
               $"receivers={receivers} ring_full_total={ringFull}";
    }

    private static double Pct(List<long> v, double p)
    {
        if (v.Count == 0)
            return 0;
        v.Sort();
        return v[(int)Math.Round((v.Count - 1) * p)] / 10.0;
    }
}

/// <summary>
/// One send thread for one ring and one NDI source (design B05):
/// sends each new slot straight from shared memory with the engine's timecode, and when no
/// new slot arrives within 1.5 periods it repeats the last frame on the grid, so that
/// receivers never see black or a timecode jump while the engine restarts.
/// </summary>
internal sealed class SendLoop(ShmRing ring, IFrameSink sink, IGatewayClock clock)
{
    private readonly FrameGrid _grid = new(ring.Layout.FpsNum, ring.Layout.FpsDen);
    private ulong _lastSeq;
    private ulong _lastGridIndex;   // grid index of the last frame sent (new or repeat)
    private long _lastTimecode;     // timecode of the last frame sent
    private bool _haveFrame;
    private ulong _lastNewIndex;    // grid index of the last new frame from the engine
    private long _lastNewTime;      // gateway clock when that frame arrived
    private long _lastSendTime;     // gateway clock at the last send (new or repeat)
    private int _receivers = -1;    // receivers at the last refresh; -1 = not asked yet

    /// <summary>How often the last frame is repeated while nobody receives the source.</summary>
    internal static readonly long IdleRepeatEvery = FrameGrid.TicksPerSecond;

    public SendStats Stats { get; private set; } = new();
    public long TotalNew { get; private set; }
    public long TotalRepeats { get; private set; }
    public long TotalDropped { get; private set; }

    public SendStats TakeStats()
    {
        var s = Stats;
        Stats = new SendStats();
        return s;
    }

    public void UpdateReceivers()
    {
        _receivers = sink.Connections();
        ring.SetReceivers(_receivers);
    }

    private NdiVideoFrame Describe(nint data, long timecode) => new(
        ring.Layout.Width, ring.Layout.Height, ring.Layout.FourCC,
        ring.Layout.FpsNum, ring.Layout.FpsDen, ring.Layout.LineStride, timecode, data);

    /// <summary>One iteration; does not wait.</summary>
    public StepResult Step()
    {
        if (ring.TryClaim(_lastSeq, out var f))
        {
            long now = clock.Now();
            if (_lastSeq != 0 && f.Info.Seq > _lastSeq + 1)
            {
                long gap = (long)(f.Info.Seq - _lastSeq - 1);
                Stats.Dropped += gap;
                TotalDropped += gap;
            }
            // Timecodes must keep increasing, also when a repeat already used the grid index
            // that a (restarted or late) engine now publishes. Such a frame gets the smallest
            // larger timecode, and the gateway's position stays on the *engine's* grid, so that
            // the next engine frame is on time again: an overlap costs one frame, it never
            // shifts all later frames.
            ulong index = f.Info.GridIndex;
            long timecode = f.Info.Timecode;
            if (_haveFrame && (index <= _lastGridIndex || timecode <= _lastTimecode))
            {
                timecode = _lastTimecode + 1;
                index = _lastGridIndex;
                Stats.TimecodeAdjusted++;
            }
            long t0 = clock.Now();
            sink.Send(Describe(f.Data, timecode));
            long t1 = clock.Now();
            ring.Sent(f.Slot, t1);
            Stats.SendCall.Add(t1 - t0);
            Stats.EngineToSend.Add(Math.Max(0, t0 - f.Info.PublishTime));
            Stats.New++;
            TotalNew++;
            _lastSeq = f.Info.Seq;
            _lastGridIndex = index;
            _lastTimecode = timecode;
            _haveFrame = true;
            _lastNewIndex = f.Info.GridIndex;
            _lastNewTime = now;
            _lastSendTime = t1;
            return StepResult.SentNew;
        }

        if (!_haveFrame)
            return StepResult.Idle;

        // Repeats extrapolate the engine's grid from the arrival of its last frame, using
        // only this process's monotonic clock (no assumption that the two processes'
        // UTC anchors agree). The repeat for index L + j is sent at arrival(L) + (j + 0.5)
        // periods: the first after 1.5 periods without a new frame, and always half a
        // period after the engine would have published, so that an engine that comes back
        // wins over the repeat and its timecodes are taken over unchanged.
        long t = clock.Now();
        long elapsed = t - _lastNewTime - _grid.Period / 2;
        if (elapsed < _grid.Period)
            return StepResult.Idle;
        // Nobody receives the source: the engine publishes nothing then, and repeating at the full
        // frame rate would only cost CPU. One frame per second keeps the source alive; the full
        // rate is back at the next refresh of the receiver count (250 ms) after someone connects.
        if (_receivers == 0 && t - _lastSendTime < IdleRepeatEvery)
            return StepResult.Idle;
        ulong idx = _lastNewIndex + (ulong)(elapsed / _grid.Period);
        if (idx <= _lastGridIndex)
            return StepResult.Idle;
        if (!ring.TryReclaimInflight(out nint data))
            return StepResult.Idle;
        long tc = Math.Max(_grid.TimeOf(idx), _lastTimecode + 1);
        sink.Send(Describe(data, tc));
        _lastSendTime = clock.Now();
        ring.Sent(ring.InflightSlot, _lastSendTime);
        _lastGridIndex = idx;
        _lastTimecode = tc;
        Stats.Repeats++;
        TotalRepeats++;
        return StepResult.Repeated;
    }

    /// <summary>
    /// Runs until cancelled or until the ring header changes (returns true then: the
    /// caller flushes the sink and reopens). Receivers are refreshed every 250 ms and the
    /// header is checked every 500 ms, both on this thread; statistics go to <paramref name="log"/>.
    /// </summary>
    public bool Run(TimeSpan statsInterval, Action<string> log, CancellationToken token)
    {
        long receiversEvery = FrameGrid.TicksPerSecond / 4;
        long headerEvery = FrameGrid.TicksPerSecond / 2;
        long statsEvery = statsInterval.Ticks;
        long nextReceivers = 0, nextHeader = clock.Now() + headerEvery, nextStats = clock.Now() + statsEvery;
        while (!token.IsCancellationRequested)
        {
            var r = Step();
            long now = clock.Now();
            if (now >= nextReceivers)
            {
                UpdateReceivers();
                nextReceivers = now + receiversEvery;
            }
            if (now >= nextHeader)
            {
                if (ring.HeaderChanged())
                    return true;
                nextHeader = now + headerEvery;
            }
            if (now >= nextStats)
            {
                nextStats += statsEvery;
                log(TakeStats().Format(sink.Connections(), ring.RingFullSkips));
            }
            if (r == StepResult.Idle)
                clock.Wait(1);
        }
        return false;
    }
}
