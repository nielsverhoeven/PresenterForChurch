// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Pfc.Contracts;
using Pfc.Show;
using Xunit.Abstractions;

namespace Pfc.Remote.Core.Tests;

/// <summary>The connection and the session against the real server, in-process.</summary>
public sealed class ConnectionTests(ITestOutputHelper output)
{
    private static async Task<(RemoteSession Session, PairedServer Server)> ConnectAsync(ServerRig rig, string name = "Phone A", string role = Roles.Remote)
    {
        PairedServer server = await rig.PairAsync(name, role);
        RemoteSession session = ServerRig.NewSession(name);
        await session.UseAsync(server);
        await Wait.ConnectedAsync(session);
        return (session, server);
    }

    [Fact]
    public async Task Connecting_delivers_welcome_snapshot_clients_and_latency()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        (RemoteSession session, _) = await ConnectAsync(rig);
        await using RemoteSession sessionGuard = session;

        RemoteState s = await Wait.StateAsync(session, x => x.LatencyMs is not null && x.Clients.Count == 1, "latency and clients");

        Assert.Equal(Roles.Remote, s.Role);
        Assert.Equal("Test PfC", s.ServerName);
        Assert.Equal(6, s.Service!.Items.Count);
        Assert.Equal(rig.Show.State.Seq, s.Seq);
        Assert.Equal("Phone A", s.Clients[0].DeviceName);
        Assert.True(s.LatencyMs >= 0);
    }

    [Fact]
    public async Task Next_and_previous_walk_through_every_item_type_and_the_view_models_follow()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        (RemoteSession session, _) = await ConnectAsync(rig);
        await using RemoteSession sessionGuard = session;
        var haptics = new RecordingHaptics();
        using var control = new ControlViewModel(session, haptics, new TestDispatcher());
        using var service = new ServiceViewModel(session, haptics, new TestDispatcher());
        using var slides = new SlidesViewModel(session, haptics, new TestDispatcher());

        // Nothing is live yet.
        Assert.Equal(AppResources.Get("Control_NothingLive"), control.LiveText);
        Assert.Equal(6, service.Items.Count);

        // Tap the first item: it goes live.
        await service.GotoCommand.ExecuteAsync(service.Items[0]);
        await Wait.PropertyAsync(control, () => control.ItemTitle, t => t == "Welcome", "welcome live");
        Assert.Equal("Welcome placeholder", control.LiveText);
        await Wait.ForAsync(() => service.Items[0].IsLive, "service.Items[0].IsLive = true");

        // Walk forward through all 14 slides: 13 more taps.
        var seen = new List<string> { control.ItemTitle + "/" + control.LiveLabel };
        for (int i = 1; i < DemoService.TotalSlides; i++)
        {
            long before = control.Seq;
            await control.NextCommand.ExecuteAsync(null);
            await Wait.PropertyAsync(control, () => control.Seq, q => q > before, $"slide {i}");
            seen.Add(control.ItemTitle + "/" + control.LiveLabel);
        }

        Assert.Equal(DemoService.TotalSlides, seen.Count);
        Assert.Equal(["Welcome/T1", "Placeholder Song One/V1", "Placeholder Song One/C", "Placeholder Song One/V2", "Placeholder Song One/C"],
            seen.Skip(0).Take(5).ToArray());
        Assert.Equal("Placeholder Reading 1:1-4/R1", seen[5]);
        Assert.Equal("Announcements/T3", seen[12]);
        Assert.Equal("Blessing/T1", seen[^1]);
        Assert.Equal(AppResources.Get("Control_EndOfService"), control.NextLabel);
        Assert.Equal("Blessing", service.Items[^1].Title);
        await Wait.ForAsync(() => service.Items[^1].IsLive, "service.Items[^1].IsLive = true");

        // The slide list shows the live item and marks the live slide.
        await Wait.ForAsync(() => slides.Slides.Count == 1 && slides.Slides[0].IsLive, "one slide in the list, marked live");

        // And back to the start, across item boundaries.
        for (int i = 1; i < DemoService.TotalSlides; i++)
        {
            long before = control.Seq;
            await control.PreviousCommand.ExecuteAsync(null);
            await Wait.PropertyAsync(control, () => control.Seq, q => q > before, $"back {i}");
        }

        Assert.Equal("Welcome", control.ItemTitle);
        Assert.Equal(rig.Show.State.Seq, control.Seq);
        Assert.Equal(DemoService.TotalSlides - 1 + DemoService.TotalSlides - 1, haptics.Successes - 1); // every tap acknowledged (+1 for the item tap)
        Assert.Equal(0, haptics.Failures);
    }

    [Fact]
    public async Task The_next_slide_preview_follows_the_live_slide()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        (RemoteSession session, _) = await ConnectAsync(rig);
        await using RemoteSession sessionGuard = session;
        using var control = new ControlViewModel(session, new RecordingHaptics(), new TestDispatcher());

        Assert.True((await session.GotoItemAsync("song-1")).IsOk);
        await Wait.PropertyAsync(control, () => control.NextLabel, l => l.Contains('C', StringComparison.Ordinal), "next label");

        Assert.Equal(AppResources.Format("Control_NextPrefix", "C"), control.NextLabel);
        Assert.Equal("Chorus placeholder line", control.NextText);
        Assert.Equal("First placeholder line\nSecond placeholder line", control.LiveText);
    }

    [Fact]
    public async Task Two_clients_see_each_others_changes_and_each_other()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        (RemoteSession a, _) = await ConnectAsync(rig, "Phone A");
        (RemoteSession b, _) = await ConnectAsync(rig, "Phone B");
        await using RemoteSession guardA = a;
        await using RemoteSession guardB = b;
        using var controlA = new ControlViewModel(a, new RecordingHaptics(), new TestDispatcher());
        using var controlB = new ControlViewModel(b, new RecordingHaptics(), new TestDispatcher());

        await Wait.PropertyAsync(controlA, () => controlA.OtherDevices, n => n == 1, "A sees B");
        await Wait.PropertyAsync(controlB, () => controlB.OtherDevices, n => n == 1, "B sees A");
        // The text follows the number in a separate change, so wait for it too.
        await Wait.PropertyAsync(controlA, () => controlA.OthersText, t => t == AppResources.Get("Control_OthersOne"), "text about B");

        Assert.True((await a.GotoItemAsync("song-2")).IsOk);
        await Wait.PropertyAsync(controlB, () => controlB.ItemTitle, t => t == "Placeholder Song Two", "B follows A");
        Assert.True((await b.NextAsync()).IsOk);
        await Wait.PropertyAsync(controlA, () => controlA.LiveLabel, l => l == "B", "A follows B");

        // The operator (the desktop app) changes things too.
        rig.Show.Execute(new OutputBlank(true), CommandOrigin.Operator);
        await Wait.PropertyAsync(controlA, () => controlA.IsBlank, v => v, "blank seen by A");
        await Wait.PropertyAsync(controlB, () => controlB.IsBlank, v => v, "blank seen by B");

        await b.DisposeAsync();
        await Wait.PropertyAsync(controlA, () => controlA.OtherDevices, n => n == 0, "A sees B leave");
    }

    [Fact]
    public async Task Blank_and_logo_send_explicit_on_and_off()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        (RemoteSession session, _) = await ConnectAsync(rig);
        await using RemoteSession sessionGuard = session;
        using var control = new ControlViewModel(session, new RecordingHaptics(), new TestDispatcher());

        await control.ToggleBlankCommand.ExecuteAsync(null);
        await Wait.PropertyAsync(control, () => control.IsBlank, v => v, "blank on");
        Assert.True(rig.Show.State.Blank);

        await control.ToggleBlankCommand.ExecuteAsync(null);
        await Wait.PropertyAsync(control, () => control.IsBlank, v => !v, "blank off");
        Assert.False(rig.Show.State.Blank);

        await control.ToggleLogoCommand.ExecuteAsync(null);
        await Wait.PropertyAsync(control, () => control.IsLogo, v => v, "logo on");
        Assert.True(rig.Show.State.Logo);
    }

    [Fact]
    public async Task Slide_and_item_taps_put_the_right_thing_live()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        (RemoteSession session, _) = await ConnectAsync(rig);
        await using RemoteSession sessionGuard = session;
        var dispatcher = new TestDispatcher();
        using var control = new ControlViewModel(session, new RecordingHaptics(), dispatcher);
        using var service = new ServiceViewModel(session, new RecordingHaptics(), dispatcher);
        using var slides = new SlidesViewModel(session, new RecordingHaptics(), dispatcher);

        await service.GotoCommand.ExecuteAsync(service.Items[1]); // song 1
        await Wait.PropertyAsync(slides, () => slides.Slides.Count, n => n == 4, "four slides");
        Assert.Equal("Placeholder Song One", slides.ItemTitle);
        await Wait.ForAsync(() => slides.Slides[0].IsLive, "slides.Slides[0].IsLive = true");

        await slides.GotoCommand.ExecuteAsync(slides.Slides[2]); // V2
        await Wait.PropertyAsync(control, () => control.LiveLabel, l => l == "V2", "V2 live");
        await Wait.ForAsync(() => slides.Slides[2].IsLive, "slides.Slides[2].IsLive = true");
        await Wait.ForAsync(() => !slides.Slides[0].IsLive, "slides.Slides[0].IsLive = false");
        Assert.Equal(2, rig.Show.State.Live!.Index);
    }

    [Fact]
    public async Task A_stale_expected_seq_gives_conflict_and_changes_nothing()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        (RemoteSession session, PairedServer server) = await ConnectAsync(rig);
        await using RemoteSession sessionGuard = session;
        await using var connection = new RemoteConnection(server, ServerRig.Fast());
        connection.Start();
        await Wait.UntilAsync(h => connection.StateChanged += _ => h(), _ => { }, () => connection.State, s => s.Synced, null, "synced");
        Assert.True((await connection.GotoItemAsync("song-1")).IsOk);
        long seq = rig.Show.State.Seq;

        CommandOutcome stale = await connection.ExecuteAsync(id => Commands.Next(id, seq - 1));

        Assert.Equal(CommandResultKind.Conflict, stale.Kind);
        Assert.Equal(seq, rig.Show.State.Seq);
        Assert.Equal(0, rig.Show.State.Live!.Index);

        // "Just refresh": the connection's state catches up, and a Next with the right seq works.
        RemoteState fresh = await Wait.UntilAsync(h => connection.StateChanged += _ => h(), _ => { }, () => connection.State, s => s.Seq == seq, null, "refreshed");
        Assert.Equal(seq, fresh.Seq);
        Assert.True((await connection.NextAsync()).IsOk);
    }

    [Fact]
    public async Task The_same_request_id_twice_counts_once()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairedServer server = await rig.PairAsync();
        await using var connection = new RemoteConnection(server, ServerRig.Fast());
        connection.Start();
        await Wait.UntilAsync(h => connection.StateChanged += _ => h(), _ => { }, () => connection.State, s => s.Synced, null, "synced");
        Assert.True((await connection.GotoItemAsync("song-1")).IsOk);
        long seq = rig.Show.State.Seq;
        CommandMessage next = Commands.Next("dup-1");

        CommandOutcome first = await connection.ExecuteAsync(next);
        CommandOutcome second = await connection.ExecuteAsync(next);

        Assert.True(first.IsOk);
        Assert.True(second.IsOk);
        Assert.Equal(seq + 1, rig.Show.State.Seq); // advanced once, although sent twice
        Assert.Equal(1, rig.Show.State.Live!.Index);
    }

    [Fact]
    public async Task A_dropped_server_is_reconnected_with_a_snapshot_first_and_nothing_is_replayed()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        (RemoteSession session, _) = await ConnectAsync(rig);
        await using RemoteSession sessionGuard = session;
        using var control = new ControlViewModel(session, new RecordingHaptics(), new TestDispatcher());
        Assert.True((await session.GotoItemAsync("song-1")).IsOk);
        await Wait.PropertyAsync(control, () => control.ItemTitle, t => t.Length > 0, "live");

        await rig.StopAsync();
        await Wait.StateAsync(session, s => s.Status == ConnectionStatus.Reconnecting, "reconnecting");
        Assert.False(control.CanControl);
        Assert.True(control.ShowBanner);
        Assert.Equal(AppResources.Get("Status_Reconnecting"), control.BannerText);

        // A tap while disconnected is refused, not queued.
        long seqBefore = rig.Show.State.Seq;
        CommandOutcome refused = await session.NextAsync();
        Assert.Equal(CommandResultKind.NotConnected, refused.Kind);
        await control.StepAsync(true);
        Assert.True(control.HasFeedback);

        // The show moves on while the phone is away.
        rig.Show.Execute(new SlideNext(), CommandOrigin.Operator);

        var stopwatch = Stopwatch.StartNew();
        await rig.RestartAsync();
        RemoteState back = await Wait.ConnectedAsync(session);
        stopwatch.Stop();
        output.WriteLine($"Server restart to Connected: {stopwatch.ElapsedMilliseconds} ms");

        Assert.Equal(rig.Show.State.Seq, back.Seq); // the snapshot reflects the operator's change
        Assert.Equal(seqBefore + 1, rig.Show.State.Seq); // only the operator's step: the refused taps were never replayed
        Assert.Equal(rig.Show.State.Live!.Index, back.Live!.SlideIndex);
        await Wait.PropertyAsync(control, () => control.CanControl, v => v, "controls enabled again");

        // The time includes starting the server again. The best of a few restarts: a shared build machine can stall one
        // start, which says nothing about how fast the phone comes back.
        TimeSpan best = stopwatch.Elapsed;
        for (int i = 0; i < 2 && best >= TimeSpan.FromSeconds(2.5); i++)
        {
            await rig.StopAsync();
            await Wait.StateAsync(session, s => s.Status == ConnectionStatus.Reconnecting, "reconnecting again");
            stopwatch.Restart();
            await rig.RestartAsync();
            await Wait.ConnectedAsync(session);
            stopwatch.Stop();
            output.WriteLine($"Server restart to Connected: {stopwatch.ElapsedMilliseconds} ms");
            best = stopwatch.Elapsed < best ? stopwatch.Elapsed : best;
        }

        Assert.True(best < TimeSpan.FromSeconds(2.5), $"reconnect took {best.TotalMilliseconds:0} ms at best");
    }

    [Fact]
    public async Task Resume_reconnects_at_once_with_a_fresh_snapshot()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        (RemoteSession session, _) = await ConnectAsync(rig);
        await using RemoteSession sessionGuard = session;
        int connectsBefore = rig.ConnectCount;

        session.OnResume();
        await Wait.UntilAsync(h => rig.Server.ClientConnected += _ => h(), _ => { }, () => rig.ConnectCount, c => c == connectsBefore + 1, null, "second connection");
        await Wait.ConnectedAsync(session);

        Assert.Equal(connectsBefore + 1, rig.ConnectCount);
    }

    [Fact]
    public async Task A_revoked_device_goes_to_revoked_and_the_token_is_deleted()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairedServer server = await rig.PairAsync();
        var store = new InMemorySecureStore();
        await using RemoteSession session = ServerRig.NewSession("Phone", store: store);
        await session.UseAsync(server);
        await Wait.ConnectedAsync(session);
        Assert.NotNull(await store.GetAsync(RemoteSession.StoreKey));
        using var control = new ControlViewModel(session, new RecordingHaptics(), new TestDispatcher());
        int pairingChanged = 0;
        session.PairingChanged += () => Interlocked.Increment(ref pairingChanged);

        Assert.True(await rig.Server.RevokeDeviceAsync(server.DeviceId));
        await Wait.StateAsync(session, s => s.Status == ConnectionStatus.Revoked, "revoked");
        await Wait.UntilAsync(h => session.PairingChanged += h, _ => { }, () => Volatile.Read(ref pairingChanged), count => count >= 1, null, "pairing change reported");

        Assert.Null(await store.GetAsync(RemoteSession.StoreKey));
        Assert.Null(session.Server);
        Assert.Equal(BannerKind.Revoked, control.Banner);
        Assert.False(control.CanControl);
        Assert.True(control.BannerHasAction);
    }

    [Fact]
    public async Task A_revoked_token_cannot_reconnect()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairedServer server = await rig.PairAsync();
        Assert.True(await rig.Server.RevokeDeviceAsync(server.DeviceId));
        await using var connection = new RemoteConnection(server, ServerRig.Fast());
        connection.Start();

        RemoteState s = await Wait.UntilAsync(h => connection.StateChanged += _ => h(), _ => { }, () => connection.State, x => x.Status == ConnectionStatus.Revoked, null, "revoked");

        Assert.False(s.Synced);
    }

    [Fact]
    public async Task A_different_protocol_version_gives_UnsupportedVersion_and_stops_reconnecting()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairedServer server = await rig.PairAsync();
        RemoteConnectionOptions options = ServerRig.Fast();
        options.ClientApiVersion = ContractConstants.ApiVersion + 1;
        await using var connection = new RemoteConnection(server, options);
        connection.Start();

        RemoteState s = await Wait.UntilAsync(h => connection.StateChanged += _ => h(), _ => { }, () => connection.State, x => x.Status == ConnectionStatus.UnsupportedVersion, null, "unsupported");

        Assert.Equal(VersionDirection.Unknown, s.Version!.Direction);
        int connects = rig.ConnectCount;
        await Task.Delay(300); // negative check: no further attempts may follow (nothing to wait for)
        Assert.Equal(connects, rig.ConnectCount);
        Assert.Equal(ConnectionStatus.UnsupportedVersion, connection.State.Status);
    }

    [Theory]
    [InlineData(0, VersionDirection.ServerOlder, "Status_UnsupportedServerOlder")]
    [InlineData(2, VersionDirection.ServerNewer, "Status_UnsupportedServerNewer")]
    public async Task A_welcome_with_another_version_says_which_side_is_older(int serverVersion, VersionDirection direction, string textKey)
    {
        await using FakeServer fake = await FakeServer.StartAsync(socket: async (ws, _) =>
        {
            await SocketIo.ReadAsync(ws);
            await SocketIo.SendAsync(ws, new WelcomeMessage(serverVersion, "Fake", Roles.Remote, "d1"));
            while (await SocketIo.ReadAsync(ws) is not null)
            {
            }
        });
        var server = new PairedServer("Fake", "127.0.0.1", fake.Port, fake.Spki, "token", "d1", Roles.Remote);
        await using var session = new RemoteSession(new InMemorySecureStore(), new DeviceIdentity("Phone", Platforms.Android), _ => ServerRig.Fast());
        await session.UseAsync(server);
        using var control = new ControlViewModel(session, new RecordingHaptics(), new TestDispatcher());

        RemoteState s = await Wait.StateAsync(session, x => x.Status == ConnectionStatus.UnsupportedVersion, "unsupported");

        Assert.Equal(direction, s.Version!.Direction);
        await Wait.PropertyAsync(control, () => control.BannerText, t => t == AppResources.Get(textKey), "banner");
        Assert.False(control.CanControl);
    }

    [Fact]
    public async Task A_stage_viewer_can_watch_but_not_control()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        (RemoteSession session, _) = await ConnectAsync(rig, "Stage screen", Roles.StageViewer);
        await using RemoteSession sessionGuard = session;
        var haptics = new RecordingHaptics();
        using var control = new ControlViewModel(session, haptics, new TestDispatcher());
        using var service = new ServiceViewModel(session, haptics, new TestDispatcher());
        rig.Show.Execute(new ItemGoto("song-1"), CommandOrigin.Operator);
        await Wait.PropertyAsync(control, () => control.ItemTitle, t => t == "Placeholder Song One", "watching");
        long seq = rig.Show.State.Seq;

        Assert.True(control.IsReadOnly);
        Assert.False(control.CanControl);
        Assert.False(control.NextCommand.CanExecute(null));
        Assert.False(control.ToggleBlankCommand.CanExecute(null));
        Assert.False(service.GotoCommand.CanExecute(service.Items[0]));
        Assert.Equal(BannerKind.ReadOnly, control.Banner);
        Assert.Equal(CommandResultKind.Forbidden, (await session.NextAsync()).Kind);
        await control.StepAsync(true);
        Assert.Equal(AppResources.Get("Feedback_Forbidden"), control.Feedback);
        Assert.Equal(1, haptics.Failures);
        Assert.Equal(seq, rig.Show.State.Seq);
    }

    [Fact]
    public async Task Service_changes_made_at_the_operator_reach_the_service_list()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        (RemoteSession session, _) = await ConnectAsync(rig);
        await using RemoteSession sessionGuard = session;
        using var service = new ServiceViewModel(session, new RecordingHaptics(), new TestDispatcher());
        Assert.Equal(6, service.Items.Count);

        Pfc.Domain.CompiledService original = DemoService.Create();
        rig.Show.Execute(new ServiceUpdate(original with { Name = "Evening", Items = [.. original.Items.Take(3)] }), CommandOrigin.Operator);

        await Wait.PropertyAsync(service, () => service.ServiceName, n => n == "Evening", "shortened service");
        Assert.Equal(3, service.Items.Count);
        Assert.Equal("Evening", service.ServiceName);
    }

    [Fact]
    public async Task A_wrong_pin_is_rejected_and_not_retried_until_asked()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairedServer real = await rig.PairAsync();
        PairedServer wrongPin = real with { SpkiHash = Convert.ToBase64String(new byte[32]) };
        await using var connection = new RemoteConnection(wrongPin, ServerRig.Fast());
        connection.Start();

        RemoteState s = await Wait.UntilAsync(h => connection.StateChanged += _ => h(), _ => { }, () => connection.State, x => x.Status == ConnectionStatus.CertificateRejected, null, "rejected");

        Assert.False(s.Synced);
        Assert.Equal(0, rig.ConnectCount); // the TLS handshake failed: the server never saw a WebSocket
    }

    [Fact]
    public async Task A_command_in_flight_when_the_socket_drops_is_reported_lost_and_never_resent()
    {
        var received = new List<string>();
        await using FakeServer fake = await FakeServer.StartAsync(socket: async (ws, index) =>
        {
            ClientMessage? hello = await SocketIo.ReadAsync(ws);
            lock (received)
            {
                received.Add($"{index}:hello");
            }

            Assert.IsType<HelloMessage>(hello);
            await SocketIo.SendAsync(ws, new WelcomeMessage(ContractConstants.ApiVersion, "Fake", Roles.Remote, "d1"));
            var live = new LiveState("a", "A", 0, "L", "t", null, [], false, false);
            await SocketIo.SendAsync(ws, new SnapshotMessage(1, new Pfc.Contracts.ServiceOutline("s", "S", [new ServiceItemInfo("a", ItemKinds.Text, "A", 1)]), live));
            while (await SocketIo.ReadAsync(ws) is { } message)
            {
                if (message is CommandMessage { Name: CommandNames.Ping } ping)
                {
                    await SocketIo.SendAsync(ws, new PongMessage(ping.Args!.ClientTime!.Value, 0, ping.RequestId));
                    continue;
                }

                var command = (CommandMessage)message;
                lock (received)
                {
                    received.Add($"{index}:{command.Name}");
                }

                if (index == 1)
                {
                    ws.Abort(); // die without answering
                    return;
                }

                await SocketIo.SendAsync(ws, new ResultMessage(command.RequestId, ResultStatus.Ok, 2));
            }
        });
        var server = new PairedServer("Fake", "127.0.0.1", fake.Port, fake.Spki, "token", "d1", Roles.Remote);
        await using var connection = new RemoteConnection(server, ServerRig.Fast());
        connection.Start();
        await Wait.UntilAsync(h => connection.StateChanged += _ => h(), _ => { }, () => connection.State, s => s.Synced, null, "synced");

        CommandOutcome outcome = await connection.NextAsync();

        Assert.Equal(CommandResultKind.ConnectionLost, outcome.Kind);
        await Wait.UntilAsync(h => connection.StateChanged += _ => h(), _ => { }, () => connection.State, s => s.Synced && s.Status == ConnectionStatus.Connected, null, "reconnected");
        // Second connection: hello only, no replay of the lost command.
        CommandOutcome after = await connection.NextAsync();
        lock (received)
        {
            Assert.Equal(["1:hello", "1:slide.next", "2:hello", "2:slide.next"], received);
        }

        Assert.Equal(CommandResultKind.Ok, after.Kind);
    }

    [Fact]
    public async Task The_session_restores_the_pairing_after_an_app_restart_and_clears_a_damaged_entry()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairedServer server = await rig.PairAsync();
        var store = new InMemorySecureStore();
        await using (RemoteSession first = ServerRig.NewSession("Phone", store: store))
        {
            await first.UseAsync(server);
            await Wait.ConnectedAsync(first);
        }

        await using RemoteSession second = ServerRig.NewSession("Phone", store: store);
        Assert.True(await second.RestoreAsync());
        await Wait.ConnectedAsync(second);
        Assert.Equal(server, second.Server);

        var damaged = new InMemorySecureStore();
        await damaged.SetAsync(RemoteSession.StoreKey, "{ nonsense");
        await using RemoteSession third = ServerRig.NewSession("Phone", store: damaged);
        Assert.False(await third.RestoreAsync());
        Assert.Null(await damaged.GetAsync(RemoteSession.StoreKey));
        Assert.Equal(ConnectionStatus.NotPaired, third.State.Status);
    }

    [Fact]
    public async Task Forgetting_deletes_the_pairing_and_disconnects()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairedServer server = await rig.PairAsync();
        var store = new InMemorySecureStore();
        await using RemoteSession session = ServerRig.NewSession("Phone", store: store);
        await session.UseAsync(server);
        await Wait.ConnectedAsync(session);

        await session.ForgetAsync();

        Assert.Null(session.Server);
        Assert.Null(await store.GetAsync(RemoteSession.StoreKey));
        Assert.Equal(ConnectionStatus.NotPaired, session.State.Status);
        Assert.Equal(CommandResultKind.NotConnected, (await session.NextAsync()).Kind);
    }

    [Fact]
    public async Task Tap_to_ok_round_trip_on_loopback()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairedServer server = await rig.PairAsync();
        await using var connection = new RemoteConnection(server, ServerRig.Fast());
        connection.Start();
        await Wait.UntilAsync(h => connection.StateChanged += _ => h(), _ => { }, () => connection.State, s => s.Synced, null, "synced");
        Assert.True((await connection.GotoItemAsync("song-1")).IsOk);

        // Warm up (JIT, TLS, buffers), then measure alternating next/previous taps, each based on the current seq.
        for (int i = 0; i < 50; i++)
        {
            _ = await (i % 2 == 0 ? connection.NextAsync() : connection.PreviousAsync());
            await Wait.UntilAsync(h => connection.StateChanged += _ => h(), _ => { }, () => connection.State, s => s.Seq == rig.Show.State.Seq, null, "in sync");
        }

        var samples = new List<double>();
        for (int i = 0; i < 300; i++)
        {
            CommandOutcome o = await (i % 2 == 0 ? connection.NextAsync() : connection.PreviousAsync());
            Assert.True(o.IsOk, $"tap {i}: {o.Kind}");
            samples.Add(o.RoundTrip.TotalMilliseconds);
            await Wait.UntilAsync(h => connection.StateChanged += _ => h(), _ => { }, () => connection.State, s => s.Seq == rig.Show.State.Seq, null, "in sync");
        }

        samples.Sort();
        double p50 = Stats.Percentile(samples, 0.50);
        double p95 = Stats.Percentile(samples, 0.95);
        double p99 = Stats.Percentile(samples, 0.99);
        output.WriteLine($"tap -> ok round trip on loopback (n={samples.Count}): p50 {p50:F2} ms, p95 {p95:F2} ms, p99 {p99:F2} ms, max {samples[^1]:F2} ms");
        Assert.True(p95 < 30, $"p95 {p95:F2} ms; the norm is half the round trip <= 30 ms");
    }
}
