// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Net.Sockets;
using Pfc.App;
using Pfc.Domain;
using Pfc.Engine.Client;
using Pfc.Show;

namespace Pfc.App.Tests;

/// <summary>Every part fails on its own and says why; the rest keeps working.</summary>
public class DegradationTests
{
    [Fact]
    public async Task Missing_engine_binary_leaves_library_show_and_remote_working()
    {
        await using AppFixture f = await AppFixture.StartAsync(with: o => o with { EnginePath = Path.Combine(Path.GetTempPath(), "does-not-exist", "pfc-engine") });
        PfcApplication app = f.App;
        Assert.Null(app.Outputs);
        Assert.Equal(SupervisorState.Failed, app.Status.Engine.State);
        Assert.Contains("pfc-engine", app.Status.Engine.Message, StringComparison.Ordinal);
        Assert.NotEmpty(app.Status.Outputs);
        Assert.All(app.Status.Outputs, o => Assert.Equal(AppOutputState.Error, o.State));
        Assert.False(app.Preview.TryGetSize(PreviewKind.Audience, out _, out _));
        Assert.True(app.Status.Remote.Running);

        // The show still works, and a remote client can still pair.
        Assert.Equal(CommandStatus.Ok, app.Show.Execute(new SlideNext(), CommandOrigin.Operator).Status);
        (HttpStatusCode status, _, _) = await f.PairAsync();
        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Fact]
    public async Task Port_in_use_is_reported_and_the_rest_keeps_running()
    {
        using var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        int port = ((IPEndPoint)blocker.LocalEndpoint).Port;
        await using AppFixture f = await AppFixture.StartAsync(with: o => o with { EnableEngine = false, Port = port });
        PfcApplication app = f.App;
        Assert.Null(app.Server);
        Assert.False(app.Status.Remote.Running);
        Assert.Contains(port.ToString(System.Globalization.CultureInfo.InvariantCulture), app.Status.Remote.Message, StringComparison.Ordinal);
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => app.BeginPairing("remote"));
        Assert.Contains("port", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CommandStatus.Ok, app.Show.Execute(new SlideNext(), CommandOrigin.Operator).Status);
    }

    [Fact]
    public async Task Address_that_is_not_ours_is_refused_with_a_reason()
    {
        await using AppFixture f = await AppFixture.StartAsync(with: o => o with { EnableEngine = false, BindAddress = IPAddress.Parse("203.0.113.77") });
        Assert.False(f.App.Status.Remote.Running);
        Assert.Contains("203.0.113.77", f.App.Status.Remote.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Remote_settings_are_applied_and_stored()
    {
        await using AppFixture f = await AppFixture.StartAsync(with: o => o with { EnableEngine = false });
        PfcApplication app = f.App;
        int first = app.Server!.Endpoint!.Port;
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int free = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        await app.ApplyRemoteSettingsAsync("127.0.0.1", free);
        Assert.Equal(free, app.Server!.Endpoint!.Port);
        Assert.NotEqual(first, free);
        (string? bind, int port) = await AppSettings.LoadRemoteSettingsAsync(app.Library);
        Assert.Equal("127.0.0.1", bind);
        Assert.Equal(free, port);
        await Assert.ThrowsAsync<ArgumentException>(() => app.ApplyRemoteSettingsAsync("not an address", 47800));
    }

    [Fact]
    public async Task Last_service_is_loaded_and_the_engine_can_be_disabled()
    {
        await using AppFixture f = await AppFixture.StartAsync(with: o => o with { EnableEngine = false, EnableRemote = false });
        Assert.NotNull(f.App.Show.Service);
        Assert.Equal(DemoContent.ServiceName, f.App.Show.Service!.Name);
        Assert.False(f.App.Status.Remote.Running);
        Assert.Equal("The engine is disabled (--no-engine).", f.App.Status.Engine.Message);
    }

    [Fact]
    public void Straight_alpha_is_premultiplied_correctly()
    {
        byte[] src = [200, 100, 50, 255, 200, 100, 50, 0, 200, 100, 50, 128, 255, 255, 255, 1];
        var dst = new byte[16];
        PixelConverter.PremultiplyBgra(src, 16, dst, 16, 4, 1);
        Assert.Equal(new byte[] { 200, 100, 50, 255 }, dst[..4]);
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, dst[4..8]);
        Assert.Equal(new byte[] { 100, 50, 25, 128 }, dst[8..12]);
        Assert.Equal(new byte[] { 1, 1, 1, 1 }, dst[12..16]);
    }

    [Fact]
    public void Host_command_line_is_parsed_and_checked()
    {
        Pfc.Host.HostOptions o = Pfc.Host.HostOptions.Parse(["--library", "/tmp/x.db", "--bind", "192.0.2.5", "--port", "47800", "--demo", "--pair-code", "123456"]);
        Assert.Equal("/tmp/x.db", o.Library);
        Assert.Equal(IPAddress.Parse("192.0.2.5"), o.Bind);
        Assert.Equal(47800, o.Port);
        Assert.True(o.Demo);
        Assert.Equal("123456", o.PairCode);
        Assert.Throws<ArgumentException>(() => Pfc.Host.HostOptions.Parse(["--pair-code", "12"]));
        Assert.Throws<ArgumentException>(() => Pfc.Host.HostOptions.Parse(["--bind", "nope"]));
        Assert.Throws<ArgumentException>(() => Pfc.Host.HostOptions.Parse(["--unknown"]));
    }

    [Fact]
    public void Default_address_is_never_a_wildcard()
    {
        IPAddress? a = NetworkSelector.PickDefault();
        Assert.True(a is null || (!IPAddress.Any.Equals(a) && !IPAddress.IsLoopback(a)));
    }
}
