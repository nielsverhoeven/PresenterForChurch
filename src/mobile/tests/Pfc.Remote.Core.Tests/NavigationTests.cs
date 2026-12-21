// SPDX-License-Identifier: GPL-3.0-only
using System.Net.WebSockets;
using Pfc.Contracts;

namespace Pfc.Remote.Core.Tests;

/// <summary>
/// Fast double taps and conflicts: scripted server, so that "the event has not arrived yet" and "someone else moved the slide" are
/// exact situations and not races.
/// </summary>
public sealed class NavigationTests
{
    private static readonly ServiceOutline Outline = new("s", "S", [new ServiceItemInfo("a", ItemKinds.Song, "A", 6)]);

    private static LiveState Live(int slide) => new("a", "A", slide, "L" + slide, "text " + slide, null, [], false, false);

    /// <summary>A server that owns the real counter and slide, and only tells the client what the script lets it tell.</summary>
    private sealed class Script : IDisposable
    {
        private readonly SemaphoreSlim _send = new(1, 1);
        private WebSocket? _ws;

        /// <summary>The server's real counter (may be ahead of what the client was told).</summary>
        public long Seq { get; set; } = 10;
        public int Slide { get; set; } = 1;
        public long AnnouncedSeq { get; set; } = 10;
        public int AnnouncedSlide { get; set; } = 1;

        /// <summary>When true every step is followed by an event, like the real server does.</summary>
        public bool PublishEvents { get; set; }

        public List<string> Log { get; } = [];
        public List<long?> NextExpected { get; } = [];

        public async Task SendAsync(ServerMessage message)
        {
            await _send.WaitAsync();
            try
            {
                if (_ws is { State: WebSocketState.Open } ws)
                {
                    await SocketIo.SendAsync(ws, message);
                }
            }
            finally
            {
                _send.Release();
            }
        }

        public void Dispose() => _send.Dispose();

        public async Task RunAsync(WebSocket ws, int connection)
        {
            _ = connection;
            _ws = ws;
            await SocketIo.ReadAsync(ws);
            await SendAsync(new WelcomeMessage(ContractConstants.ApiVersion, "Fake", Roles.Remote, "d1"));
            await SendAsync(new SnapshotMessage(AnnouncedSeq, Outline, Live(AnnouncedSlide)));
            while (await SocketIo.ReadAsync(ws) is { } message)
            {
                if (message is not CommandMessage command)
                {
                    continue;
                }

                if (command.Name == CommandNames.Ping)
                {
                    await SendAsync(new PongMessage(command.Args!.ClientTime!.Value, 0, command.RequestId));
                }
                else if (command.Name == CommandNames.SnapshotRequest)
                {
                    lock (Log)
                    {
                        Log.Add("snapshot.request");
                    }

                    AnnouncedSeq = Seq;
                    AnnouncedSlide = Slide;
                    await SendAsync(new SnapshotMessage(Seq, Outline, Live(Slide)));
                    await SendAsync(new ResultMessage(command.RequestId, ResultStatus.Ok, Seq));
                }
                else
                {
                    lock (Log)
                    {
                        Log.Add($"recv {command.Name} expected={command.ExpectedSeq}");
                        NextExpected.Add(command.ExpectedSeq);
                    }

                    ResultMessage result;
                    if (command.ExpectedSeq is { } e && e != Seq)
                    {
                        result = new ResultMessage(command.RequestId, ResultStatus.Conflict, Seq, ErrorCodes.Conflict);
                    }
                    else
                    {
                        Seq++;
                        Slide += command.Name == CommandNames.SlideNext ? 1 : -1;
                        result = new ResultMessage(command.RequestId, ResultStatus.Ok, Seq);
                    }

                    await SendAsync(result);
                    lock (Log)
                    {
                        Log.Add($"sent {result.Status} seq={result.Seq}");
                    }

                    if (PublishEvents && result.Status == ResultStatus.Ok)
                    {
                        AnnouncedSeq = Seq;
                        AnnouncedSlide = Slide;
                        await SendAsync(new EventMessage(Seq, Live(Slide)));
                    }
                }
            }
        }
    }

    private static async Task<(FakeServer Fake, RemoteConnection Connection)> StartAsync(Script script)
    {
        FakeServer fake = await FakeServer.StartAsync(socket: script.RunAsync);
        var server = new PairedServer("Fake", "127.0.0.1", fake.Port, fake.Spki, "token", "d1", Roles.Remote);
        var connection = new RemoteConnection(server, ServerRig.Fast());
        connection.Start();
        await Wait.UntilAsync(h => connection.StateChanged += _ => h(), _ => { }, () => connection.State, s => s.Synced, null, "synced");
        return (fake, connection);
    }

    [Fact]
    public async Task A_double_tap_makes_two_steps_even_when_the_event_of_the_first_has_not_arrived()
    {
        using var script = new Script(); // never publishes an event: the worst case of "one round trip"
        (FakeServer fake, RemoteConnection connection) = await StartAsync(script);
        await using FakeServer _ = fake;
        await using RemoteConnection __ = connection;

        CommandOutcome[] outcomes = await Task.WhenAll(connection.NextAsync(), connection.NextAsync());

        Assert.All(outcomes, o => Assert.True(o.IsOk, o.Kind.ToString()));
        Assert.Equal(3, script.Slide);
        Assert.Equal([10L, 11L], script.NextExpected);
        // The second tap was sent only after the first one was answered.
        Assert.Equal(["recv slide.next expected=10", "sent ok seq=11", "recv slide.next expected=11", "sent ok seq=12"], script.Log);
    }

    [Fact]
    public async Task A_double_tap_against_the_real_server_pair_of_steps_never_conflicts()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairedServer paired = await rig.PairAsync();
        await using var connection = new RemoteConnection(paired, ServerRig.Fast());
        connection.Start();
        await Wait.UntilAsync(h => connection.StateChanged += _ => h(), _ => { }, () => connection.State, s => s.Synced, null, "synced");
        Assert.True((await connection.GotoItemAsync("song-1")).IsOk);

        for (int i = 0; i < 3; i++)
        {
            CommandOutcome[] outcomes = await Task.WhenAll(connection.NextAsync(), connection.PreviousAsync());
            Assert.All(outcomes, o => Assert.True(o.IsOk, o.Kind.ToString()));
        }

        Assert.Equal(0, rig.Show.State.Live!.Index); // three next+previous pairs: back where we started
    }

    [Fact]
    public async Task A_tap_during_an_unrelated_outline_change_is_retried_once_and_makes_one_step()
    {
        // The server counter moved (somebody edited the service outline) but the client was not told yet; the live slide is unchanged.
        using var script = new Script { Seq = 11 };
        (FakeServer fake, RemoteConnection connection) = await StartAsync(script);
        await using FakeServer _ = fake;
        await using RemoteConnection __ = connection;

        CommandOutcome outcome = await connection.NextAsync();

        Assert.True(outcome.IsOk, outcome.Kind.ToString());
        Assert.Equal(2, script.Slide); // exactly one step
        Assert.Equal([10L, 11L], script.NextExpected); // one try with the old seq, one retry with the fresh one
    }

    [Fact]
    public async Task A_tap_when_another_remote_moved_the_slide_is_a_conflict_and_does_not_step()
    {
        using var script = new Script { Seq = 11, Slide = 3 }; // somebody else went to slide 3
        (FakeServer fake, RemoteConnection connection) = await StartAsync(script);
        await using FakeServer _ = fake;
        await using RemoteConnection __ = connection;

        CommandOutcome outcome = await connection.NextAsync();

        Assert.Equal(CommandResultKind.Conflict, outcome.Kind);
        Assert.Equal(3, script.Slide); // unchanged: the tap was not applied to a slide the user had not seen
        Assert.Single(script.NextExpected);
        Assert.Equal(11, connection.State.Seq); // the state was refreshed
        Assert.Equal(3, connection.State.Live!.SlideIndex);
    }

    [Fact]
    public async Task The_conflict_message_survives_the_state_change_it_is_about_and_goes_with_the_next_one()
    {
        using var script = new Script { Seq = 11, Slide = 3 };
        FakeServer fake = await FakeServer.StartAsync(socket: script.RunAsync);
        await using FakeServer _ = fake;
        var server = new PairedServer("Fake", "127.0.0.1", fake.Port, fake.Spki, "token", "d1", Roles.Remote);
        await using var session = new RemoteSession(new InMemorySecureStore(), new DeviceIdentity("Phone", Platforms.Android), _ => ServerRig.Fast());
        await session.UseAsync(server);
        using var control = new ControlViewModel(session, new RecordingHaptics(), new ImmediateDispatcher());
        await Wait.PropertyAsync(control, () => control.CanControl, c => c, "can control");

        await control.NextCommand.ExecuteAsync(null);

        // The snapshot that brings the client to seq 11 must not wipe the message, whether it lands before or after the answer.
        await Wait.PropertyAsync(control, () => control.Seq, q => q == 11, "snapshot applied");
        Assert.Equal(AppResources.Get("Feedback_Conflict"), control.Feedback);
        Assert.True(control.HasFeedback);

        // The next change (seq 12) is a new situation: the old message goes.
        await script.SendAsync(new EventMessage(12, Live(4)));
        await Wait.PropertyAsync(control, () => control.Feedback, f => f.Length == 0, "message cleared by the next change");
    }
}
