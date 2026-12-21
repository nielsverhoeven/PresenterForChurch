// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Concurrent;
using Pfc.Domain;
using Pfc.Show;
using static Pfc.Show.Tests.Helpers;

namespace Pfc.Show.Tests;

public class EventAndUsageTests
{
    private sealed class Sink : IShowUsageSink
    {
        public ConcurrentQueue<SongUsage> Items { get; } = new();

        public void SongWentLive(SongUsage usage) => Items.Enqueue(usage);
    }

    [Fact]
    public void StateChangedIsRaisedOutsideTheLockAndInOrder()
    {
        using var c = Loaded();
        var seen = new List<long>();
        c.StateChanged += s =>
        {
            // Re-entrant command from a handler must not deadlock.
            if (s.Live is null)
            {
                _ = c.State;
            }

            seen.Add(s.Seq);
        };
        c.Do(new SlideNext());
        c.Do(new SlideNext());
        c.Do(new SlideNext());
        Assert.Equal(3, seen.Count);
        Assert.Equal(seen.OrderBy(x => x), seen);
        Assert.Equal(c.State.Seq, seen[^1]);
    }

    [Fact]
    public void NoEventWhenNothingChanged()
    {
        using var c = Loaded();
        int n = 0;
        c.StateChanged += _ => n++;
        c.Do(new OutputBlank(false));
        c.Do(new SlidePrev());
        Assert.Equal(0, n);
    }

    [Fact]
    public void ReentrantCommandFromHandlerIsDeliveredInOrder()
    {
        using var c = Loaded();
        var seen = new List<long>();
        c.StateChanged += s =>
        {
            seen.Add(s.Seq);
            if (s.Live?.Index == 0 && s.Live.ItemId == "A")
            {
                c.Do(new OutputBlank(true));
            }
        };
        c.Do(new SlideNext());
        Assert.Equal(2, seen.Count);
        Assert.True(seen[0] < seen[1]);
    }

    [Fact]
    public void ThrowingHandlerDoesNotBreakTheControllerOrOtherHandlers()
    {
        var errors = new List<Exception>();
        using var c = new ShowController(onHandlerError: errors.Add);
        c.Do(new ServiceLoad(Abc()));
        int ok = 0;
        c.StateChanged += _ => throw new InvalidOperationException("boom");
        c.StateChanged += _ => ok++;
        Assert.Equal(CommandStatus.Ok, c.Do(new SlideNext()).Status);
        Assert.Equal(1, ok);
        Assert.Single(errors);
    }

    [Fact]
    public void ObservableSubscription()
    {
        using var c = Loaded();
        var seen = new List<ShowState>();
        using IDisposable sub = c.Subscribe(new Obs(seen.Add));
        c.Do(new SlideNext());
        sub.Dispose();
        c.Do(new SlideNext());
        Assert.Single(seen);
    }

    private sealed class Obs(Action<ShowState> next) : IObserver<ShowState>
    {
        public void OnCompleted() { }

        public void OnError(Exception error) { }

        public void OnNext(ShowState value) => next(value);
    }

    [Fact]
    public void ConcurrentCommandsKeepStateConsistent()
    {
        using var c = Loaded(Service(1, Item("A", 50), Item("B", 50), Item("C", 50)));
        var seqs = new ConcurrentQueue<long>();
        c.StateChanged += s => seqs.Enqueue(s.Seq);
        Parallel.For(0, 8, _ =>
        {
            for (int i = 0; i < 100; i++)
            {
                c.Do(i % 3 == 0 ? new SlidePrev() : new SlideNext());
            }
        });
        long[] arr = seqs.ToArray();
        Assert.Equal(arr.OrderBy(x => x).ToArray(), arr); // delivered in order
        Assert.Equal(arr.Distinct().Count(), arr.Length);
        Assert.Equal(c.State.Seq, arr[^1]);
        Assert.NotNull(c.State.Live);
    }

    [Fact]
    public void ExecuteCostsMicroseconds()
    {
        using var c = Loaded(Service(1, Item("A", 500), Item("B", 500)));
        c.Do(new SlideNext());
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 500; i++)
        {
            c.Do(new SlideNext());
        }

        sw.Stop();
        Assert.True(sw.Elapsed.TotalMilliseconds / 500 < 1.0, $"avg {sw.Elapsed.TotalMilliseconds / 500} ms per command");
    }

    [Fact]
    public void SongUsageIsLoggedOncePerSongPerService()
    {
        var sink = new Sink();
        var now = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
        var c = new ShowController(usageSink: sink, timeProvider: new FixedTime(now));
        c.Execute(new ServiceLoad(Service(9, Item("T", 1), Item("S1", 3, songId: 11, ccli: "555", title: "Song One"), Item("S2", 1, songId: 12))), Op);
        c.Do(new SlideNext()); // text item: no usage
        c.Do(new SlideNext()); // S1:0
        c.Do(new SlideNext()); // S1:1
        c.Do(new SlidePrev());
        c.Do(new SlideNext());
        c.Do(new SlideNext()); // S1:2
        c.Do(new SlideNext()); // S2:0
        c.Do(new SlideGoto("S1", 0));
        c.Dispose();
        SongUsage[] items = sink.Items.ToArray();
        Assert.Equal([11L, 12L], items.Select(u => u.SongId));
        Assert.Equal("Song One", items[0].Title);
        Assert.Equal("555", items[0].CcliNumber);
        Assert.Equal(9, items[0].ServiceId);
        Assert.Equal(now, items[0].At);
    }

    [Fact]
    public void SongUsageIsLoggedAgainInANewService()
    {
        var sink = new Sink();
        var c = new ShowController(usageSink: sink);
        c.Execute(new ServiceLoad(Service(1, Item("S1", 1, songId: 11))), Op);
        c.Do(new SlideNext());
        c.Execute(new ServiceLoad(Service(2, Item("S1", 1, songId: 11))), Op);
        c.Do(new SlideNext());
        c.Do(new SlideGoto("S1", 0));
        c.Dispose();
        Assert.Equal([1L, 2L], sink.Items.Select(u => u.ServiceId));
    }

    [Fact]
    public void SongUsageViaTake()
    {
        var sink = new Sink();
        var c = new ShowController(usageSink: sink);
        c.Execute(new ServiceLoad(Service(1, Item("S1", 2, songId: 11))), Op);
        c.Do(new PreviewSelect("S1", 1));
        Assert.Empty(sink.Items);
        c.Do(new Take());
        c.Dispose();
        Assert.Single(sink.Items);
    }

    [Fact]
    public void ThrowingUsageSinkDoesNotAffectNavigation()
    {
        var errors = new ConcurrentQueue<Exception>();
        var c = new ShowController(usageSink: new Throwing(), onHandlerError: errors.Enqueue);
        c.Execute(new ServiceLoad(Service(1, Item("S1", 2, songId: 11))), Op);
        Assert.Equal(CommandStatus.Ok, c.Do(new SlideNext()).Status);
        c.Dispose();
        Assert.Single(errors);
    }

    private sealed class Throwing : IShowUsageSink
    {
        public void SongWentLive(SongUsage usage) => throw new InvalidOperationException("sink down");
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
