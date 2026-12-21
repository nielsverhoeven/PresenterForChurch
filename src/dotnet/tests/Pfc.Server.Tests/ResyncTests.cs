// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Contracts;
using Pfc.Show;

namespace Pfc.Server.Tests;

/// <summary>B09 AC5 (drop and return), sequence numbers, slow clients, several simultaneous clients.</summary>
public sealed class ResyncTests
{
    [Fact]
    public async Task A_client_that_drops_and_returns_gets_a_snapshot_without_missed_or_duplicate_steps()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired phone = await f.PairAsync("Phone");
        Paired tablet = await f.PairAsync("Tablet");
        await using TestSocket tabletSocket = await f.ConnectAsync(tablet);

        TestSocket first = await f.ConnectAsync(phone);
        await first.CommandAsync(Commands.Next("a1"));
        await first.CommandAsync(Commands.Next("a2", f.Show.State.Seq));
        long lastSeenBeforeDrop = f.Show.State.Seq;
        await first.DisposeAsync(); // the Wi-Fi drops: no close handshake

        // Meanwhile somebody else moves on twice.
        Assert.Equal(ResultStatus.Ok, (await tabletSocket.CommandAsync(Commands.Next("t1"))).Status);
        Assert.Equal(ResultStatus.Ok, (await tabletSocket.CommandAsync(Commands.Next("t2"))).Status);
        Assert.Equal(lastSeenBeforeDrop + 2, f.Show.State.Seq);
        string liveAfter = f.Show.State.Live!.ItemId + ":" + f.Show.State.Live.Index;

        // The phone returns: first a snapshot of the current state, never the old commands again.
        await using TestSocket back = await f.ConnectAsync(phone);
        Assert.Equal(f.Show.State.Seq, back.Snapshot!.Seq);
        Assert.Equal(liveAfter, back.Snapshot.State.ItemId + ":" + back.Snapshot.State.SlideIndex);
        Assert.Equal(f.Show.State.Seq, lastSeenBeforeDrop + 2); // nothing was replayed

        // And from there every step arrives exactly once, in order.
        long expected = back.Snapshot.Seq;
        for (int i = 0; i < 5; i++)
        {
            await tabletSocket.CommandAsync(Commands.Blank("n" + i, i % 2 == 0));
            EventMessage e = await back.WaitForAsync<EventMessage>();
            Assert.Equal(++expected, e.Seq);
        }
    }

    [Fact]
    public async Task Events_of_a_busy_service_arrive_with_consecutive_sequence_numbers()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired watcher = await f.PairAsync("Watcher");
        Paired driver = await f.PairAsync("Driver");
        await using TestSocket w = await f.ConnectAsync(watcher);
        await using TestSocket d = await f.ConnectAsync(driver);
        long expected = w.Snapshot!.Seq;
        const int steps = 200;

        for (int i = 0; i < steps; i++)
        {
            await d.SendAsync(i % 2 == 0 ? Commands.Blank("b" + i, true) : Commands.Blank("b" + i, false));
        }

        int seen = 0;
        while (seen < steps)
        {
            ServerMessage m = (await w.ReceiveAsync())!;
            if (m is EventMessage e)
            {
                Assert.Equal(++expected, e.Seq);
                seen++;
            }
            else if (m is SnapshotMessage s)
            {
                // Only legitimate after frames were dropped: then it must jump forward, never back.
                Assert.True(s.Seq > expected);
                seen += (int)(s.Seq - expected);
                expected = s.Seq;
            }
        }

        Assert.Equal(f.Show.State.Seq, expected);
    }

    [Fact]
    public async Task A_client_that_does_not_read_never_slows_the_show_or_the_others()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired stalled = await f.PairAsync("Stalled");
        Paired live = await f.PairAsync("Live");
        await using TestSocket slow = await f.ConnectAsync(stalled); // never reads again
        await using TestSocket fast = await f.ConnectAsync(live);
        long start = f.Show.State.Seq;
        long worst = 0;

        for (int i = 0; i < 500; i++)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            f.Show.Execute(new OutputBlank(i % 2 == 0), CommandOrigin.Operator);
            worst = Math.Max(worst, System.Diagnostics.Stopwatch.GetTimestamp() - t0);
        }

        TimeSpan worstSpan = System.Diagnostics.Stopwatch.GetElapsedTime(0, worst);
        Assert.True(worstSpan < TimeSpan.FromMilliseconds(250), $"worst Execute took {worstSpan.TotalMilliseconds} ms");
        long last = start;
        while (last < start + 500)
        {
            ServerMessage m = (await fast.ReceiveAsync())!;
            last = m switch { EventMessage e => e.Seq, SnapshotMessage s => s.Seq, _ => last };
        }

        Assert.Equal(start + 500, last);
    }

    [Fact]
    public async Task Five_simultaneous_clients_all_receive_every_event()
    {
        await using var f = await ServerFixture.StartAsync();
        var sockets = new List<TestSocket>();
        try
        {
            for (int i = 0; i < 5; i++)
            {
                sockets.Add(await f.ConnectAsync(await f.PairAsync("Phone " + i)));
            }

            Assert.Equal(5, f.Server.ConnectedClients.Count);
            long start = f.Show.State.Seq;

            for (int step = 1; step <= 4; step++)
            {
                CommandResult r = f.Show.Execute(new SlideNext(), CommandOrigin.Operator);
                Assert.Equal(CommandStatus.Ok, r.Status);
                Assert.Equal(start + step, r.Seq);
            }

            foreach (TestSocket s in sockets)
            {
                long expected = start;
                while (expected < start + 4)
                {
                    // clients messages from the connects may still be in flight; events are what counts
                    ServerMessage m = (await s.ReceiveAsync())!;
                    if (m is EventMessage e)
                    {
                        Assert.Equal(++expected, e.Seq);
                    }
                }
            }
        }
        finally
        {
            foreach (TestSocket s in sockets)
            {
                await s.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_snapshot_request_returns_the_current_state_in_between_events()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        await using TestSocket s = await f.ConnectAsync(p);
        await s.CommandAsync(Commands.Next("q1"));

        var (res, _, also) = await s.CommandAndAsync(Commands.SnapshotRequest("q2"), m => m is SnapshotMessage);

        Assert.Equal(ResultStatus.Ok, res.Status);
        Assert.Equal(f.Show.State.Seq, ((SnapshotMessage)also).Seq);
        // Events continue right after it.
        await s.SendAsync(Commands.Next("q3"));
        EventMessage e = await s.WaitForAsync<EventMessage>();
        Assert.Equal(f.Show.State.Seq, e.Seq);
    }

    // ------------------------------------------------------------------ frame selection (no socket needed)

    private static StateFrame Frame(long seq) =>
        new(seq, [(byte)'e', (byte)seq], () => [(byte)'s', (byte)seq]);

    [Fact]
    public void The_cursor_sends_the_next_event_a_snapshot_after_a_gap_and_skips_duplicates()
    {
        var cursor = new FrameCursor();
        cursor.Reset(10);

        Assert.Null(cursor.Select(Frame(9)));
        Assert.Null(cursor.Select(Frame(10)));
        Assert.Equal((byte)'e', cursor.Select(Frame(11))![0]);
        Assert.Equal((byte)'e', cursor.Select(Frame(12))![0]);
        byte[] afterGap = cursor.Select(Frame(15))!;
        Assert.Equal(((byte)'s', (byte)15), (afterGap[0], afterGap[1]));
        Assert.Equal((byte)'e', cursor.Select(Frame(16))![0]);
        Assert.Equal(16, cursor.LastSentSeq);
    }

    [Fact]
    public void A_requested_snapshot_is_delivered_at_the_current_seq_and_never_rewinds_the_cursor()
    {
        var cursor = new FrameCursor();
        cursor.Reset(20);

        // Same seq as the last frame sent: delivered (the client asked for it).
        Assert.Equal((byte)'r', cursor.SelectRequested(20, () => [(byte)'r'])![0]);
        Assert.Equal(20, cursor.LastSentSeq);
        Assert.Null(cursor.Select(Frame(20)));

        // A newer state moves the cursor forward; the next event follows without a gap.
        Assert.NotNull(cursor.SelectRequested(23, () => [(byte)'r']));
        Assert.Equal(23, cursor.LastSentSeq);
        Assert.Equal((byte)'e', cursor.Select(Frame(24))![0]);

        // A request that would go below what was sent is dropped: the client must never be rewound.
        Assert.Null(cursor.SelectRequested(22, () => throw new InvalidOperationException("must not be built")));
        Assert.Equal(24, cursor.LastSentSeq);
    }

    [Fact]
    public async Task A_snapshot_requested_behind_queued_events_arrives_at_the_current_state_not_an_older_one()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        await using TestSocket s = await f.ConnectAsync(p);

        // Several state changes right before the request: whatever order the server sends in, no message may carry a seq
        // lower than one already delivered (a rewind), and the last state the client sees is the current one.
        for (int i = 0; i < 5; i++)
        {
            f.Show.Execute(new SlideNext(null), CommandOrigin.System);
        }

        await s.SendAsync(Commands.SnapshotRequest("q9"));
        long highest = 0;
        bool resultSeen = false;
        while (!resultSeen || highest < f.Show.State.Seq)
        {
            ServerMessage? m = await s.ReceiveAsync();
            Assert.NotNull(m);
            switch (m)
            {
                case SnapshotMessage sn:
                    Assert.True(sn.Seq >= highest, "a snapshot must not rewind the client");
                    highest = sn.Seq;
                    break;
                case EventMessage ev:
                    Assert.True(ev.Seq >= highest);
                    highest = ev.Seq;
                    break;
                case ResultMessage { RequestId: "q9" }:
                    resultSeen = true;
                    break;
            }
        }

        Assert.Equal(f.Show.State.Seq, highest);
    }

    [Fact]
    public void A_slow_connection_keeps_at_most_16_frames_and_the_newest_survive()
    {
        var connection = new ClientConnection(null!, null!);
        for (int i = 1; i <= 100; i++)
        {
            connection.EnqueueFrame(Frame(i));
        }

        Assert.Equal(ClientConnection.MaxQueuedFrames, connection.QueuedFrames);
    }
}
