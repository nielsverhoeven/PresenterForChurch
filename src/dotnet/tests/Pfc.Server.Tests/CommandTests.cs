// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Contracts;
using Pfc.Domain;
using Pfc.Show;

namespace Pfc.Server.Tests;

/// <summary>B09 AC3 (idempotency), AC4 (shapes of everything the server produces, every command), AC9 (full service).</summary>
public sealed class CommandTests
{
    [Fact]
    public async Task A_repeated_slide_next_with_the_same_request_id_steps_once()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        await using TestSocket s = await f.ConnectAsync(p);
        long start = f.Show.State.Seq;

        ResultMessage first = await s.CommandAsync(Commands.Next("dup-1"));
        ResultMessage again = await s.CommandAsync(Commands.Next("dup-1"));

        Assert.Equal(first, again);
        Assert.Equal(start + 1, f.Show.State.Seq);
        Assert.Equal("item-1", f.Show.State.Live!.ItemId);
        ResultMessage other = await s.CommandAsync(Commands.Next("dup-2"));
        Assert.Equal(start + 2, other.Seq);
        Assert.Equal("item-2", f.Show.State.Live!.ItemId);
    }

    [Fact]
    public async Task The_idempotency_memory_is_per_device_and_survives_a_reconnect()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired a = await f.PairAsync("A");
        Paired b = await f.PairAsync("B");
        await using TestSocket sa = await f.ConnectAsync(a);
        await using TestSocket sb = await f.ConnectAsync(b);
        long start = f.Show.State.Seq;

        await sa.CommandAsync(Commands.Next("same"));
        await sb.CommandAsync(Commands.Next("same")); // other device: its own memory, executes
        Assert.Equal(start + 2, f.Show.State.Seq);

        await sa.CloseAsync();
        await using TestSocket again = await f.ConnectAsync(a);
        ResultMessage replay = await again.CommandAsync(Commands.Next("same"));
        Assert.Equal(start + 2, f.Show.State.Seq);
        Assert.Equal(start + 1, replay.Seq); // the stored result of the first execution
    }

    [Fact]
    public async Task The_memory_holds_the_last_64_request_ids()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        await using TestSocket s = await f.ConnectAsync(p);

        await s.CommandAsync(Commands.Blank("id-0", true));
        for (int i = 1; i < CommandDispatcher.IdempotencyCapacity; i++)
        {
            await s.CommandAsync(Commands.Blank("id-" + i, i % 2 == 1 ? false : true));
        }

        // 64 ids stored: id-0 is still remembered, even though the state moved on.
        long seq = f.Show.State.Seq;
        ResultMessage replay0 = await s.CommandAsync(Commands.Blank("id-0", false));
        Assert.Equal(seq, f.Show.State.Seq);
        Assert.Equal(f.Show.State.Seq - CommandDispatcher.IdempotencyCapacity + 1, replay0.Seq);

        // The 65th entry pushes out the oldest (id-0): repeating it now executes.
        await s.CommandAsync(Commands.Logo("id-64", true));
        long afterNew = f.Show.State.Seq;
        ResultMessage rerun = await s.CommandAsync(Commands.Logo("id-0", false));
        Assert.Equal(afterNew + 1, f.Show.State.Seq);
        Assert.Equal(afterNew + 1, rerun.Seq);
        Assert.False(f.Show.State.Logo);

        // The newest ones are still replayed.
        ResultMessage replay64 = await s.CommandAsync(Commands.Logo("id-64", true));
        Assert.Equal(afterNew, replay64.Seq);
        Assert.Equal(afterNew + 1, f.Show.State.Seq);
    }

    [Fact]
    public async Task A_request_id_is_remembered_for_60_seconds()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        await using TestSocket s = await f.ConnectAsync(p);

        await s.CommandAsync(Commands.Next("t-1"));
        long seq = f.Show.State.Seq;
        f.Time.Advance(TimeSpan.FromSeconds(59));
        await s.CommandAsync(Commands.Next("t-1"));
        Assert.Equal(seq, f.Show.State.Seq);

        f.Time.Advance(TimeSpan.FromSeconds(2));
        await s.CommandAsync(Commands.Next("t-1"));
        Assert.Equal(seq + 1, f.Show.State.Seq);
    }

    [Fact]
    public async Task Expected_seq_that_is_stale_gives_conflict_and_changes_nothing()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        await using TestSocket s = await f.ConnectAsync(p);
        long based = s.Snapshot!.Seq;

        ResultMessage ok = await s.CommandAsync(Commands.Next("c-1", based));
        Assert.Equal(ResultStatus.Ok, ok.Status);
        Assert.Equal(based + 1, ok.Seq);

        ResultMessage stale = await s.CommandAsync(Commands.Next("c-2", based));
        Assert.Equal(ResultStatus.Conflict, stale.Status);
        Assert.Equal(ErrorCodes.Conflict, stale.Error);
        Assert.Equal(based + 1, stale.Seq);
        Assert.Equal(based + 1, f.Show.State.Seq);

        ResultMessage stalePrev = await s.CommandAsync(Commands.Prev("c-3", based));
        Assert.Equal(ResultStatus.Conflict, stalePrev.Status);
        Assert.Equal("item-1", f.Show.State.Live!.ItemId);

        // With the number from the result it works again.
        Assert.Equal(ResultStatus.Ok, (await s.CommandAsync(Commands.Next("c-4", ok.Seq))).Status);
    }

    [Fact]
    public async Task Every_command_works_and_reaches_the_show_through_the_controller()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync("Op", Roles.Operator);
        await using TestSocket s = await f.ConnectAsync(p);
        string R() => s.NewRequestId();

        Assert.Equal(ResultStatus.Ok, (await s.CommandAsync(Commands.GotoItem(R(), "item-3"))).Status);
        Assert.Equal("item-3:0", Live(f));
        Assert.Equal(ResultStatus.Ok, (await s.CommandAsync(Commands.GotoSlide(R(), "item-3", 2))).Status);
        Assert.Equal("item-3:2", Live(f));
        Assert.Equal(ResultStatus.Ok, (await s.CommandAsync(Commands.Prev(R()))).Status);
        Assert.Equal("item-3:1", Live(f));
        Assert.Equal(ResultStatus.Ok, (await s.CommandAsync(Commands.Next(R()))).Status);
        Assert.Equal("item-3:2", Live(f));

        Assert.Equal(ResultStatus.Ok, (await s.CommandAsync(Commands.Blank(R(), true))).Status);
        Assert.True(f.Show.State.Blank);
        Assert.Equal(ResultStatus.Ok, (await s.CommandAsync(Commands.Blank(R(), true))).Status); // explicit, not a toggle
        Assert.True(f.Show.State.Blank);
        Assert.Equal(ResultStatus.Ok, (await s.CommandAsync(Commands.Blank(R(), false))).Status);
        Assert.False(f.Show.State.Blank);

        Assert.Equal(ResultStatus.Ok, (await s.CommandAsync(Commands.Logo(R(), true))).Status);
        Assert.True(f.Show.State.Logo);
        Assert.Equal(ResultStatus.Ok, (await s.CommandAsync(Commands.Clear(R(), Layers.Overlay))).Status);
        Assert.False(f.Show.State.Logo);

        f.Show.Execute(new MessageShow("Placeholder message"), CommandOrigin.Operator);
        f.Show.Execute(new LowerThirdShow("Placeholder title"), CommandOrigin.Operator);
        Assert.Equal(ResultStatus.Ok, (await s.CommandAsync(Commands.Clear(R(), Layers.Message))).Status);
        Assert.Null(f.Show.State.Message);
        Assert.Equal(ResultStatus.Ok, (await s.CommandAsync(Commands.Clear(R(), Layers.LowerThird))).Status);
        Assert.Null(f.Show.State.LowerThird);
        Assert.Equal(ResultStatus.Ok, (await s.CommandAsync(Commands.Clear(R(), Layers.Slide))).Status);
        Assert.Null(f.Show.State.Live);
        await s.CommandAsync(Commands.GotoItem(R(), "item-1"));
        Assert.Equal(ResultStatus.Ok, (await s.CommandAsync(Commands.Clear(R(), Layers.All))).Status);
        Assert.Null(f.Show.State.Live);

        Assert.Equal(ResultStatus.Ok, (await s.CommandAsync(Commands.SnapshotRequest(R()))).Status);
        await s.SendAsync(Commands.Ping(R(), 5));
        Assert.Equal(5, (await s.WaitForAsync<PongMessage>()).ClientTime);
    }

    [Fact]
    public async Task Bad_commands_are_answered_with_an_error_and_do_not_change_the_show()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        await using TestSocket s = await f.ConnectAsync(p);
        long seq = f.Show.State.Seq;

        ResultMessage missing = await s.CommandAsync(Commands.GotoItem("e1", "nope"));
        Assert.Equal((ResultStatus.Error, ErrorCodes.NotFound), (missing.Status, missing.Error));
        ResultMessage badSlide = await s.CommandAsync(Commands.GotoSlide("e2", "item-2", 99));
        Assert.Equal(ErrorCodes.NotFound, badSlide.Error);
        ResultMessage noArgs = await s.CommandAsync(new CommandMessage("e3", CommandNames.SlideGoto));
        Assert.Equal((ResultStatus.Error, ErrorCodes.Invalid), (noArgs.Status, noArgs.Error));
        ResultMessage badLayer = await s.CommandAsync(Commands.Clear("e4", "nonsense"));
        Assert.Equal(ErrorCodes.Invalid, badLayer.Error);
        ResultMessage unknown = await s.CommandAsync(new CommandMessage("e5", "slide.explode"));
        Assert.Equal(ErrorCodes.Invalid, unknown.Error);
        ResultMessage noOn = await s.CommandAsync(new CommandMessage("e6", CommandNames.OutputBlank));
        Assert.Equal(ErrorCodes.Invalid, noOn.Error);

        Assert.Equal(seq, f.Show.State.Seq);
        Assert.Equal(seq, missing.Seq);
    }

    [Fact]
    public async Task Garbage_on_the_socket_closes_it_without_hurting_the_server()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        await using TestSocket s = await f.ConnectAsync(p);

        await s.SendRawAsync("{\"type\":\"nonsense\"}"u8.ToArray());

        Assert.Null(await s.ReceiveAsync());
        await using TestSocket healthy = await f.ConnectAsync(p);
        Assert.Equal(ResultStatus.Ok, (await healthy.CommandAsync(Commands.Next("h1"))).Status);
    }

    [Fact]
    public async Task Next_and_prev_walk_a_whole_service_across_item_boundaries()
    {
        CompiledService service = new(9, "Mixed",
        [
            new CompiledServiceItem("a", ServiceItemKind.Song, "Song", null, [new Slide("V1", "a1"), new Slide("C", "a2")], 1),
            new CompiledServiceItem("b", ServiceItemKind.BiblePassage, "Reading", null, [new Slide("R", "b1")]),
            new CompiledServiceItem("c", ServiceItemKind.TextSlides, "Text", null, [new Slide("T1", "c1"), new Slide("T2", "c2")]),
            new CompiledServiceItem("d", ServiceItemKind.Image, "Picture", null, [new Slide("Img", string.Empty, ImagePath: "x.png")]),
        ]);
        await using var f = await ServerFixture.StartAsync(service: service);
        Paired p = await f.PairAsync();
        await using TestSocket s = await f.ConnectAsync(p);

        var forward = new List<string>();
        for (int i = 0; i < 6; i++)
        {
            Assert.Equal(ResultStatus.Ok, (await s.CommandAsync(Commands.Next(s.NewRequestId()))).Status);
            forward.Add(Live(f));
        }

        Assert.Equal(["a:0", "a:1", "b:0", "c:0", "c:1", "d:0"], forward);
        await s.CommandAsync(Commands.Next(s.NewRequestId())); // end of service: nothing changes, still ok
        Assert.Equal("d:0", Live(f));

        var backward = new List<string>();
        for (int i = 0; i < 5; i++)
        {
            await s.CommandAsync(Commands.Prev(s.NewRequestId()));
            backward.Add(Live(f));
        }

        Assert.Equal(["c:1", "c:0", "b:0", "a:1", "a:0"], backward);
    }

    // ------------------------------------------------------------------ shapes (AC4)

    [Fact]
    public async Task Everything_the_server_sends_has_the_shape_of_the_golden_files()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync("Sample phone");

        // idle event: blank with nothing live
        await using TestSocket idle = await f.ConnectAsync(p);
        var (blankResult, idleJson, _) = await idle.CommandAndAsync(Commands.Blank("g0", true), m => m is EventMessage);
        Assert.Equal(ResultStatus.Ok, blankResult.Status);
        // With nothing live the server still shows what "next" would bring: an optional member the sample leaves out.
        Golden.AssertSameShape("server.event-idle.json", idleJson, "next");
        await idle.CommandAsync(Commands.Blank("g0b", false));

        // item-2, slide 0: event, snapshot for a newcomer
        var (_, liveJson, _) = await idle.CommandAndAsync(Commands.GotoItem("g1", "item-2"), m => m is EventMessage { State.ItemId: "item-2" });
        Golden.AssertSameShape("server.event.json", liveJson);

        await using TestSocket late = await TestSocket.OpenAsync(f.BaseUri, f.Spki, null);
        await late.SendAsync(new HelloMessage(ContractConstants.ApiVersion, "Late phone", p.Token));
        await late.NextAsync<WelcomeMessage>();
        await late.NextAsync<SnapshotMessage>();
        await late.NextAsync<ClientsMessage>();
        Golden.AssertSameShape("server.welcome.json", late.RawLog[0]);
        Golden.AssertSameShape("server.snapshot.json", late.RawLog[1]);
        Golden.AssertSameShape("server.clients.json", late.RawLog[2]);

        // results
        Assert.Equal(ResultStatus.Ok, (await late.CommandAsync(Commands.Next("g2"))).Status);
        Golden.AssertSameShape("server.result-ok.json", late.RawLog.Last(r => r.Contains("\"g2\"", StringComparison.Ordinal)));
        Assert.Equal(ResultStatus.Conflict, (await late.CommandAsync(Commands.Next("g3", 1))).Status);
        Golden.AssertSameShape("server.result-conflict.json", late.RawLog.Last(r => r.Contains("\"g3\"", StringComparison.Ordinal)));
        Assert.Equal(ResultStatus.Error, (await late.CommandAsync(Commands.GotoItem("g4", "nope"))).Status);
        Golden.AssertSameShape("server.result-error.json", late.RawLog.Last(r => r.Contains("\"g4\"", StringComparison.Ordinal)));
        await late.SendAsync(Commands.Ping("g5", 1766313600000));
        await late.WaitForAsync<PongMessage>();
        Golden.AssertSameShape("server.pong.json", late.RawLog.Last());

        // service.changed: the outline changes, the live state does not
        CompiledService s0 = TestService.Create();
        CompiledService renamed = s0 with { Items = [s0.Items[0], s0.Items[1], s0.Items[2] with { Title = "Renamed reading" }] };
        f.Show.Execute(new ServiceUpdate(renamed), CommandOrigin.Operator);
        ServiceChangedMessage changed = await late.WaitForAsync<ServiceChangedMessage>();
        Assert.Equal("Renamed reading", changed.Service.Items[2].Title);
        Assert.Equal(f.Show.State.Seq, changed.Seq);
        Golden.AssertSameShape("server.service-changed.json", late.RawLog.Last());

        // bye
        await f.Server.RevokeDeviceAsync(p.DeviceId);
        await late.WaitForAsync<ByeMessage>();
        Golden.AssertSameShape("server.bye-revoked.json", late.RawLog.Last());
        Paired q = await f.PairAsync("Other");
        await using var old = await TestSocket.OpenAsync(f.BaseUri, f.Spki, null);
        await old.SendAsync(new HelloMessage(ContractConstants.ApiVersion + 1, "Phone", q.Token));
        await old.NextAsync<ByeMessage>();
        Golden.AssertSameShape("server.bye-version.json", old.RawLog.Last());
    }

    [Fact]
    public async Task Outline_and_live_change_together_is_sent_as_a_snapshot_with_the_same_seq()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        await using TestSocket s = await f.ConnectAsync(p);
        await s.CommandAndAsync(Commands.GotoSlide("x1", "item-2", 1), m => m is EventMessage { State.Label: "Chorus" }); // last slide of item-2: next is item-3
        Assert.Equal("item-3", f.Show.State.Next!.ItemId);

        CompiledService s0 = TestService.Create();
        f.Show.Execute(new ServiceUpdate(s0 with { Items = [s0.Items[0], s0.Items[1]] }), CommandOrigin.Operator);

        SnapshotMessage snap = await s.WaitForAsync<SnapshotMessage>();
        Assert.Equal(f.Show.State.Seq, snap.Seq);
        Assert.Equal(2, snap.Service.Items.Count);
        Assert.Null(snap.State.Next);
    }

    [Fact]
    public async Task Events_carry_the_slides_of_the_live_item_and_the_next_slide()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        await using TestSocket s = await f.ConnectAsync(p);

        await s.SendAsync(Commands.GotoItem("m1", "item-3"));
        EventMessage e = await s.WaitForAsync<EventMessage>(x => x.State.ItemId == "item-3");

        Assert.Equal("Sample reading", e.State.ItemTitle);
        Assert.Equal(3, e.State.Slides.Count);
        Assert.Equal(new SlideInfo(2, "R3", "Placeholder verse three"), e.State.Slides[2]);
        Assert.Equal(new NextSlideInfo("item-3", 1, "R2", "Placeholder verse two"), e.State.Next);
        Assert.Equal(f.Show.State.Seq, e.Seq);
    }

    private static string Live(ServerFixture f) => f.Show.State.Live is { } l ? $"{l.ItemId}:{l.Index}" : "-";
}
