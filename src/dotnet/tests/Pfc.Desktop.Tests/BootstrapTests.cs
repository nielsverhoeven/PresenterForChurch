// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Desktop.Tests;

public class BootstrapTests
{
    [Fact]
    public void Arguments_are_parsed()
    {
        DesktopOptions o = DesktopBootstrap.ParseArguments(["--library", "/tmp/a.db", "--no-engine"], _ => null);
        Assert.Equal("/tmp/a.db", o.LibraryPath);
        Assert.True(o.NoEngine);

        Assert.Equal("/tmp/b.db", DesktopBootstrap.ParseArguments(["--library=/tmp/b.db"], _ => null).LibraryPath);
        Assert.False(DesktopBootstrap.ParseArguments([], _ => null).NoEngine);
    }

    [Fact]
    public void Environment_variable_is_the_fallback_and_the_argument_wins()
    {
        Assert.Equal("/env/lib.db", DesktopBootstrap.ParseArguments([], k => k == "PFC_LIBRARY" ? "/env/lib.db" : null).LibraryPath);
        Assert.Equal("/arg.db", DesktopBootstrap.ParseArguments(["--library", "/arg.db"], _ => "/env/lib.db").LibraryPath);
        Assert.Null(DesktopBootstrap.ParseArguments([], _ => "  ").LibraryPath);
    }

    [Fact]
    public void Default_library_path_is_in_the_per_user_app_data_folder()
    {
        string path = DesktopBootstrap.ResolveLibraryPath(new DesktopOptions());
        Assert.EndsWith(Path.Combine("PresenterForChurch", "library.db"), path, StringComparison.Ordinal);
        Assert.True(Path.IsPathRooted(path));
        Assert.Equal(Path.GetFullPath("/tmp/x/y.db"), DesktopBootstrap.ResolveLibraryPath(new DesktopOptions("/tmp/x/y.db")));
    }

    [Fact]
    public async Task First_run_creates_the_library_and_seeds_one_service_once()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pfc-boot-" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(dir, "sub", "library.db");
        try
        {
            using (LibraryDatabase db = await DesktopBootstrap.OpenLibraryAsync(new DesktopOptions(file)))
            {
                IReadOnlyList<ServiceSummary> list = await db.Services.ListAsync();
                Assert.Equal("Sunday service", Assert.Single(list).Name);
            }

            using (LibraryDatabase db = await DesktopBootstrap.OpenLibraryAsync(new DesktopOptions(file)))
            {
                Assert.Single(await db.Services.ListAsync());
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task The_standalone_factory_gives_a_working_host_without_engine_or_server()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pfc-boot-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using IAppHost host = await DesktopBootstrap.StandaloneFactory(new DesktopOptions(Path.Combine(dir, "l.db"), true), CancellationToken.None);
            Assert.False(host.Preview.TryGetSize(PreviewProfile.Audience, out _, out _));
            Assert.Empty(host.Outputs.Outputs);
            Assert.False(host.Outputs.Ndi.RuntimeAvailable);
            Assert.Empty(host.Remote.ConnectedClients);
            await Assert.ThrowsAsync<InvalidOperationException>(() => host.Remote.BeginPairingAsync(RemoteRole.Remote));
            Assert.Empty(await host.Remote.GetPairedDevicesAsync());
            Assert.NotNull(host.Show.State);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Usage_sink_logs_a_song_that_goes_live()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        env.Show.Execute(new Pfc.Show.SlideGoto(song, 0), Pfc.Show.CommandOrigin.Operator);

        await TestEnv.WaitForAsync(() => env.Db.Usage.GetAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)).GetAwaiter().GetResult().Count == 1);
        Assert.Equal("Placeholder Song One", (await env.Db.Usage.GetAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)))[0].Title);
    }
}

public class IntegrationOptionTests
{
    [Fact]
    public void Integration_arguments_are_parsed()
    {
        DesktopOptions o = DesktopBootstrap.ParseArguments(["--demo", "--audience-windowed", "--bind", "192.0.2.5", "--port", "47801"], _ => null);
        Assert.True(o.Demo);
        Assert.True(o.AudienceWindowed);
        Assert.Equal("192.0.2.5", o.Bind);
        Assert.Equal(47801, o.Port);
        Assert.Null(DesktopBootstrap.ParseArguments(["--port", "0"], _ => null).Port);
    }

    [Fact]
    public void Setting_keys_match_those_of_the_application()
    {
        Assert.Equal(Pfc.App.AppSettings.Language, SettingNames.Language);
        Assert.Equal(Pfc.App.AppSettings.LastServiceId, SettingNames.LastServiceId);
        Assert.Equal(Pfc.App.AppSettings.AudienceEnabled, SettingNames.AudienceEnabled);
        Assert.Equal(Pfc.App.AppSettings.AudienceMonitor, SettingNames.AudienceMonitor);
        Assert.Equal(Pfc.App.AppSettings.NdiAudience, SettingNames.NdiAudience);
        Assert.Equal(Pfc.App.AppSettings.NdiStream, SettingNames.NdiStream);
        Assert.Equal(Pfc.App.AppSettings.NdiStage, SettingNames.NdiStage);
        Assert.Equal(Pfc.App.AppSettings.Transition, SettingNames.Transition);
        Assert.Equal(Pfc.App.AppSettings.TransitionMs, SettingNames.TransitionMs);
        Assert.Equal(Pfc.App.AppSettings.LogoPath, SettingNames.LogoPath);
    }

    [Fact]
    public async Task Pairing_request_is_shown_and_answered()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        var remote = (FakeRemoteHost)env.Host.Remote;
        Assert.Null(env.Main.PairingPrompt);
        remote.PendingPairing = new PairingRequestInfo("Test phone", "android", "remote", DateTimeOffset.UtcNow.AddMinutes(1));
        remote.Raise();
        Assert.Contains("Test phone", env.Main.PairingPrompt, StringComparison.Ordinal);
        env.Main.AllowPairingCommand.Execute(null);
        env.Main.DenyPairingCommand.Execute(null);
        Assert.Equal([true, false], remote.PairingAnswers);
        remote.PendingPairing = null;
        remote.Raise();
        Assert.Null(env.Main.PairingPrompt);
    }

    [Fact]
    public async Task Pairing_prompt_shows_check_code_address_and_warns_about_repeated_requests()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        var remote = (FakeRemoteHost)env.Host.Remote;
        remote.PendingPairing = new PairingRequestInfo("Test phone", "android", "remote", DateTimeOffset.UtcNow.AddMinutes(1), "192.0.2.7", "123 456");
        remote.Raise();
        Assert.Equal("123 456", env.Main.PairingCheckCode);
        Assert.Contains("192.0.2.7", env.Main.PairingDetail, StringComparison.Ordinal);
        Assert.False(env.Main.PairingWarn);

        remote.PendingPairing = new PairingRequestInfo("Test phone", "android", "remote", DateTimeOffset.UtcNow.AddMinutes(1), "192.0.2.7", "123 456", 2);
        remote.Raise();
        Assert.True(env.Main.PairingWarn);
        Assert.Contains("2", env.Main.PairingDetail, StringComparison.Ordinal);

        remote.PendingPairing = null;
        remote.Raise();
        Assert.Null(env.Main.PairingCheckCode);
        Assert.Null(env.Main.PairingDetail);
    }

    [Fact]
    public async Task Remote_screen_lists_pairing_attempts_per_address()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        var remote = (FakeRemoteHost)env.Host.Remote;
        remote.PairingAttempts = [new RemotePairingAttempt("192.0.2.9", 4, 6, true)];
        var vm = new RemoteViewModel(remote, TimeProvider.System, new ImmediateUiDispatcher(), _ => { });
        await vm.RefreshAsync();
        string line = Assert.Single(vm.Attempts);
        Assert.Contains("192.0.2.9", line, StringComparison.Ordinal);
    }
}
