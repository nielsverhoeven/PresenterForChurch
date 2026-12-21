// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using Pfc.Contracts;
using Pfc.Show;

namespace Pfc.Server.Tests;

/// <summary>B09 AC1 (authentication, revoking), handshake and roles.</summary>
public sealed class ConnectionTests
{
    [Fact]
    public async Task Rest_without_or_with_an_invalid_token_is_401()
    {
        await using var f = await ServerFixture.StartAsync();
        using var anonymous = f.Http();
        using var wrong = f.Http("not-a-token");

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(ApiPaths.State)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await wrong.GetAsync(ApiPaths.State)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await wrong.PostRawAsync(ApiPaths.Next, "{}")).Status);
        Assert.Equal(0, f.Show.State.Seq - 1); // only the service load
    }

    [Fact]
    public async Task WebSocket_upgrade_with_an_invalid_bearer_header_is_401()
    {
        await using var f = await ServerFixture.StartAsync();

        WebSocketException ex = await Assert.ThrowsAsync<WebSocketException>(() => TestSocket.OpenAsync(f.BaseUri, f.Spki, "not-a-token"));
        Assert.Contains("401", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Hello_with_an_invalid_token_or_no_token_closes_the_socket()
    {
        await using var f = await ServerFixture.StartAsync();

        foreach (string? token in new string?[] { "not-a-token", null })
        {
            await using var s = await TestSocket.OpenAsync(f.BaseUri, f.Spki, null);
            await s.SendAsync(new HelloMessage(ContractConstants.ApiVersion, "Intruder", token));
            Assert.Null(await s.ReceiveAsync());
            Assert.Equal(WebSocketCloseStatus.PolicyViolation, s.CloseStatus);
            Assert.Equal(ErrorCodes.Unauthorized, s.CloseDescription);
        }
    }

    [Fact]
    public async Task Hello_before_anything_else_is_required()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        await using var s = await TestSocket.OpenAsync(f.BaseUri, f.Spki, p.Token);

        await s.SendAsync(Commands.Next("r1"));

        Assert.Null(await s.ReceiveAsync());
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, s.CloseStatus);
    }

    [Fact]
    public async Task A_valid_token_in_the_header_or_in_hello_is_accepted_and_a_mismatch_is_not()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();

        await using (TestSocket viaHello = await f.ConnectAsync(p))
        {
            Assert.Equal(p.DeviceId, viaHello.Welcome!.DeviceId);
        }

        await using (TestSocket viaHeader = await f.ConnectAsync(p, headerToken: true))
        {
            Assert.Equal(p.DeviceId, viaHeader.Welcome!.DeviceId);
        }

        Paired other = await f.PairAsync("Other phone");
        await using TestSocket mismatch = await TestSocket.OpenAsync(f.BaseUri, f.Spki, p.Token);
        await mismatch.SendAsync(new HelloMessage(ContractConstants.ApiVersion, "Phone", other.Token));
        Assert.Null(await mismatch.ReceiveAsync());
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, mismatch.CloseStatus);
    }

    [Fact]
    public async Task A_wrong_certificate_pin_is_rejected_for_the_socket()
    {
        await using var f = await ServerFixture.StartAsync();

        await Assert.ThrowsAsync<WebSocketException>(() => TestSocket.OpenAsync(f.BaseUri, Convert.ToBase64String(new byte[32]), null));
    }

    [Fact]
    public async Task An_old_api_version_gets_bye_version()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        await using var s = await TestSocket.OpenAsync(f.BaseUri, f.Spki, null);

        await s.SendAsync(new HelloMessage(ContractConstants.ApiVersion + 1, "Phone", p.Token));

        ByeMessage bye = await s.NextAsync<ByeMessage>();
        Assert.Equal(ByeReasons.Version, bye.Reason);
        Assert.Null(await s.ReceiveAsync());
    }

    [Fact]
    public async Task Connect_sends_welcome_then_snapshot_then_clients()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync("Front phone");
        await using var s = await TestSocket.OpenAsync(f.BaseUri, f.Spki, null);

        await s.SendAsync(new HelloMessage(ContractConstants.ApiVersion, "Front phone", p.Token));
        WelcomeMessage welcome = await s.NextAsync<WelcomeMessage>();
        SnapshotMessage snapshot = await s.NextAsync<SnapshotMessage>();
        ClientsMessage clients = await s.NextAsync<ClientsMessage>();

        Assert.Equal(ContractConstants.ApiVersion, welcome.ApiVersion);
        Assert.Equal("Test server", welcome.ServerName);
        Assert.Equal(Roles.Remote, welcome.Role);
        Assert.Equal(f.Show.State.Seq, snapshot.Seq);
        Assert.Equal(3, snapshot.Service.Items.Count);
        Assert.Equal(new ConnectedClient("Front phone", Roles.Remote), Assert.Single(clients.Connected));
        Assert.Equal(p.DeviceId, Assert.Single(f.Server.ConnectedClients).DeviceId);
    }

    [Fact]
    public async Task Revoking_a_device_closes_its_sockets_immediately_with_bye_revoked_and_blocks_further_access()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        Paired bystander = await f.PairAsync("Bystander");
        await using TestSocket victim1 = await f.ConnectAsync(p);
        await using TestSocket victim2 = await f.ConnectAsync(p, headerToken: true);
        await using TestSocket other = await f.ConnectAsync(bystander);

        Assert.True(await f.Server.RevokeDeviceAsync(p.DeviceId));

        foreach (TestSocket victim in new[] { victim1, victim2 })
        {
            ByeMessage bye = await victim.WaitForAsync<ByeMessage>();
            Assert.Equal(ByeReasons.Revoked, bye.Reason);
            Assert.Null(await victim.ReceiveAsync());
        }

        Assert.False(await f.Server.RevokeDeviceAsync(p.DeviceId));
        using var http = f.Http(p.Token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(ApiPaths.State)).Status);

        // An unknown token is refused at the upgrade; a revoked device's token is let in as an anonymous socket so that hello can say "revoked" explicitly.
        WebSocketException ex = await Assert.ThrowsAsync<WebSocketException>(() => TestSocket.OpenAsync(f.BaseUri, f.Spki, "not-a-token"));
        Assert.Contains("401", ex.Message, StringComparison.Ordinal);
        await using (var viaHeader = await TestSocket.OpenAsync(f.BaseUri, f.Spki, p.Token))
        {
            await viaHeader.SendAsync(new HelloMessage(ContractConstants.ApiVersion, "Phone", null));
            Assert.Equal(ByeReasons.Revoked, (await viaHeader.NextAsync<ByeMessage>()).Reason);
        }

        // Via hello: told that it was revoked.
        await using var again = await TestSocket.OpenAsync(f.BaseUri, f.Spki, null);
        await again.SendAsync(new HelloMessage(ContractConstants.ApiVersion, "Phone", p.Token));
        Assert.Equal(ByeReasons.Revoked, (await again.NextAsync<ByeMessage>()).Reason);

        // The bystander is untouched and sees the others leave.
        ClientsMessage last = await other.WaitForAsync<ClientsMessage>(c => c.Connected.Count == 1);
        Assert.Equal("Bystander", last.Connected[0].DeviceName);
        Assert.Equal(WebSocketState.Open, other.State);
        Assert.Equal(CommandStatusOk, (await other.CommandAsync(Commands.Next("n1"))).Status);
    }

    private const string CommandStatusOk = ResultStatus.Ok;

    [Fact]
    public async Task A_stage_viewer_can_watch_but_not_navigate()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired viewer = await f.PairAsync("Stage screen", Roles.StageViewer);
        Paired remote = await f.PairAsync("Remote");
        await using TestSocket v = await f.ConnectAsync(viewer);
        await using TestSocket r = await f.ConnectAsync(remote);
        long seq = f.Show.State.Seq;

        foreach (CommandMessage c in new[]
        {
            Commands.Next("v1"), Commands.Prev("v2"), Commands.GotoSlide("v3", "item-2", 0), Commands.GotoItem("v4", "item-2"),
            Commands.Blank("v5", true), Commands.Logo("v6", true), Commands.Clear("v7", Layers.All),
        })
        {
            ResultMessage res = await v.CommandAsync(c);
            Assert.Equal(ResultStatus.Error, res.Status);
            Assert.Equal(ErrorCodes.Forbidden, res.Error);
        }

        Assert.Equal(seq, f.Show.State.Seq);

        // Read-only access still works: snapshot and ping.
        Assert.Equal(ResultStatus.Ok, (await v.CommandAsync(Commands.SnapshotRequest("v8"))).Status);
        Assert.Equal(seq, Assert.IsType<SnapshotMessage>(Assert.Single(v.Skipped, m => m is SnapshotMessage)).Seq);
        await v.SendAsync(Commands.Ping("v9", 123));
        Assert.Equal(123, (await v.WaitForAsync<PongMessage>()).ClientTime);

        // And it receives what others do.
        Assert.Equal(ResultStatus.Ok, (await r.CommandAsync(Commands.Next("r1"))).Status);
        EventMessage e = await v.WaitForAsync<EventMessage>();
        Assert.Equal("item-1", e.State.ItemId);
    }

    [Fact]
    public async Task Commands_are_executed_with_the_remote_origin_of_the_device()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        await using TestSocket s = await f.ConnectAsync(p);

        await s.CommandAsync(Commands.Next("o1"));

        Assert.Equal(new CommandOrigin(OriginKind.Remote, p.DeviceId), f.Show.State.LastOrigin);
    }

    [Fact]
    public async Task Connection_events_and_the_clients_list_follow_connects_and_disconnects()
    {
        await using var f = await ServerFixture.StartAsync();
        var connected = new List<string>();
        var disconnected = new TaskCompletionSource<ConnectedDevice>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Server.ClientConnected += c => { lock (connected) { connected.Add(c.DeviceName); } };
        f.Server.ClientDisconnected += c => disconnected.TrySetResult(c);
        Paired a = await f.PairAsync("Phone A");
        Paired b = await f.PairAsync("Phone B", Roles.Operator);

        await using TestSocket sa = await f.ConnectAsync(a);
        await using TestSocket sb = await f.ConnectAsync(b);
        ClientsMessage both = await sa.WaitForAsync<ClientsMessage>(c => c.Connected.Count == 2);
        Assert.Equal(["Phone A", "Phone B"], both.Connected.Select(c => c.DeviceName).ToArray());
        Assert.Equal(2, f.Server.ConnectedClients.Count);

        await sb.CloseAsync();
        ConnectedDevice gone = await disconnected.Task.WaitAsync(TestSocket.Timeout);
        Assert.Equal("Phone B", gone.DeviceName);
        await sa.WaitForAsync<ClientsMessage>(c => c.Connected.Count == 1);
        Assert.Equal(["Phone A", "Phone B"], connected.Order().ToArray());
    }

    [Fact]
    public async Task Binding_to_every_interface_needs_an_explicit_opt_in()
    {
        var show = new ShowController();
        var options = new RemoteServerOptions { BindAddress = IPAddress.Any };

        Assert.Throws<ArgumentException>(() => new RemoteServer(options, show, new InMemoryRemoteDeviceStore()));
        options.AllowAllInterfaces = true;
        await using var ok = new RemoteServer(options, show, new InMemoryRemoteDeviceStore());
        show.Dispose();
    }

    [Fact]
    public async Task The_certificate_is_created_once_and_reused_and_is_ecdsa_p256_for_ten_years()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pfc-cert-" + Guid.NewGuid().ToString("N"));
        string first;
        await using (var a = await ServerFixture.StartAsync(dataDir: dir))
        {
            first = a.Spki;
        }

        await using (var b = await ServerFixture.StartAsync(dataDir: dir))
        {
            Assert.Equal(first, b.Spki);
            using var cert = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12FromFile(Path.Combine(dir, ServerCertificate.FileName), null);
            Assert.Equal("1.2.840.10045.2.1", cert.GetKeyAlgorithm());
            Assert.Equal(256, cert.GetECDsaPublicKey()!.KeySize);
            Assert.True(cert.NotAfter - cert.NotBefore > TimeSpan.FromDays(3640));
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(dir, ServerCertificate.FileName)));
            }
        }
    }
}
