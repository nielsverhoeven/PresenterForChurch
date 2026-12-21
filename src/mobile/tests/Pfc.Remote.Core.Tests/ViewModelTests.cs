// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using Pfc.Contracts;

namespace Pfc.Remote.Core.Tests;

public sealed class ViewModelTests
{
    private static PairingViewModel NewPairing(ServerRig rig, RemoteSession session, FakeDiscovery discovery, bool scan = true) =>
        new(session, new PairingClient(new DeviceIdentity("Phone", Platforms.Android), TimeSpan.FromSeconds(5)), discovery, new TestDispatcher(), scan);

    [Fact]
    public async Task Pairing_with_a_typed_code_connects_the_session()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        await using RemoteSession session = ServerRig.NewSession();
        var discovery = new FakeDiscovery();
        using PairingViewModel vm = NewPairing(rig, session, discovery);
        PairedServer? paired = null;
        vm.Paired += p => paired = p;

        Assert.False(vm.ConnectCommand.CanExecute(null));
        vm.Address = rig.Address;
        Assert.False(vm.ConnectCommand.CanExecute(null));
        vm.Code = rig.Offer().Code;
        Assert.True(vm.ConnectCommand.CanExecute(null));
        await vm.ConnectCommand.ExecuteAsync(null);

        Assert.NotNull(paired);
        Assert.False(vm.HasError);
        Assert.False(vm.IsBusy);
        Assert.Equal(string.Empty, vm.Code);
        await Wait.ConnectedAsync(session);
        Assert.Equal(paired, session.Server);
    }

    [Fact]
    public async Task Pairing_with_a_scanned_qr_connects_and_a_bad_scan_shows_a_message()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        await using RemoteSession session = ServerRig.NewSession();
        using PairingViewModel vm = NewPairing(rig, session, new FakeDiscovery());

        await vm.PairWithQrAsync("https://not-a-pfc-code");
        Assert.True(vm.HasError);
        Assert.Equal(PairingFailure.InvalidQr, vm.Failure);
        Assert.Equal(AppResources.Get("Err_InvalidQr"), vm.ErrorText);
        Assert.Null(session.Server);

        await vm.PairWithQrAsync(rig.Offer().QrPayload);
        Assert.False(vm.HasError);
        await Wait.ConnectedAsync(session);
    }

    [Fact]
    public async Task A_wrong_code_shows_the_proof_message_and_a_chosen_server_fills_the_address()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        await using RemoteSession session = ServerRig.NewSession();
        var discovery = new FakeDiscovery();
        using PairingViewModel vm = NewPairing(rig, session, discovery);
        rig.Offer();

        vm.StartDiscovery();
        Assert.True(discovery.Started);
        Assert.False(vm.HasServers);
        discovery.Add(new DiscoveredServer("Desk PC", "127.0.0.1", rig.Port));
        Assert.True(vm.HasServers);
        vm.SelectedServer = vm.Servers[0];
        Assert.Equal(rig.Address, vm.Address);

        vm.Code = "000 000";
        await vm.ConnectCommand.ExecuteAsync(null);

        Assert.Equal(PairingFailure.ProofInvalid, vm.Failure);
        Assert.Equal(AppResources.Get("Err_ProofInvalid"), vm.ErrorText);
        Assert.Null(session.Server);
        vm.StopDiscovery();
        Assert.False(discovery.Started);
    }

    [Fact]
    public async Task The_pairing_screen_explains_why_the_device_is_back()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairedServer server = await rig.PairAsync();
        await using RemoteSession session = ServerRig.NewSession();
        using PairingViewModel vm = NewPairing(rig, session, new FakeDiscovery());
        await session.UseAsync(server);
        await Wait.ConnectedAsync(session);
        Assert.False(vm.HasNotice);

        await rig.Server.RevokeDeviceAsync(server.DeviceId);
        await Wait.PropertyAsync(vm, () => vm.HasNotice, v => v, "notice");

        Assert.Equal(AppResources.Get("Status_Revoked"), vm.NoticeText);
    }

    [Fact]
    public void Rate_limit_messages_carry_the_wait_time()
    {
        string text = PairingViewModel.Describe(new PairingException(PairingFailure.RateLimited, "x", 42));
        Assert.Contains("42", text, StringComparison.Ordinal);
    }

    // ---- hardware keys

    private static async Task<(ServerRig Rig, RemoteSession Session, ControlViewModel Control, SettingsViewModel Settings, KeyRouter Router)> KeyRigAsync()
    {
        ServerRig rig = await ServerRig.StartAsync();
        PairedServer server = await rig.PairAsync();
        RemoteSession session = ServerRig.NewSession();
        await session.UseAsync(server);
        await Wait.ConnectedAsync(session);
        var dispatcher = new TestDispatcher();
        var control = new ControlViewModel(session, new RecordingHaptics(), dispatcher);
        var settings = new SettingsViewModel(session, new InMemorySettingsStore(), dispatcher);
        Assert.True((await session.GotoItemAsync("song-1")).IsOk);
        await Wait.PropertyAsync(control, () => control.ItemTitle, t => t.Length > 0, "live");
        return (rig, session, control, settings, new KeyRouter(control, settings));
    }

    [Fact]
    public async Task Volume_keys_and_clicker_keys_page_the_service_while_the_control_screen_is_active()
    {
        (ServerRig rig, RemoteSession session, ControlViewModel control, SettingsViewModel settings, KeyRouter router) = await KeyRigAsync();
        await using (rig)
        await using (session)
        using (control)
        using (settings)
        {
            router.IsActive = true;

            Assert.True(router.TryHandle(RemoteKey.VolumeDown, isRepeat: false)); // next
            await Wait.PropertyAsync(control, () => control.LiveLabel, l => l == "C", "next via volume down");
            Assert.True(router.TryHandle(RemoteKey.VolumeUp, isRepeat: false)); // previous
            await Wait.PropertyAsync(control, () => control.LiveLabel, l => l == "V1", "previous via volume up");
            Assert.True(router.TryHandle(RemoteKey.PageDown, false));
            await Wait.PropertyAsync(control, () => control.LiveLabel, l => l == "C", "page down");
            Assert.True(router.TryHandle(RemoteKey.Left, false));
            await Wait.PropertyAsync(control, () => control.LiveLabel, l => l == "V1", "left arrow");
            Assert.True(router.TryHandle(RemoteKey.Space, false));
            await Wait.PropertyAsync(control, () => control.LiveLabel, l => l == "C", "space");
            long seq = rig.Show.State.Seq;

            // A held key repeats: swallowed, but it must not skip slides.
            Assert.True(router.TryHandle(RemoteKey.VolumeDown, isRepeat: true));
            Assert.Equal(seq, rig.Show.State.Seq);
        }
    }

    [Fact]
    public async Task Keys_are_ignored_when_the_screen_is_not_active_and_volume_keys_can_be_switched_off()
    {
        (ServerRig rig, RemoteSession session, ControlViewModel control, SettingsViewModel settings, KeyRouter router) = await KeyRigAsync();
        await using (rig)
        await using (session)
        using (control)
        using (settings)
        {
            long seq = rig.Show.State.Seq;

            Assert.False(router.TryHandle(RemoteKey.VolumeDown, false)); // not active: the system handles it (volume)
            Assert.False(router.TryHandle(RemoteKey.Right, false));
            router.IsActive = true;
            settings.VolumeKeysEnabled = false;
            Assert.False(router.TryHandle(RemoteKey.VolumeDown, false)); // off: the system volume works normally
            Assert.True(router.TryHandle(RemoteKey.Right, false)); // a keyboard still works

            await Wait.PropertyAsync(control, () => control.LiveLabel, l => l == "C", "arrow worked");
            Assert.Equal(seq + 1, rig.Show.State.Seq);
        }
    }

    [Fact]
    public async Task A_key_press_while_disconnected_reports_it_instead_of_doing_nothing()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        await using RemoteSession session = ServerRig.NewSession(); // not paired
        var haptics = new RecordingHaptics();
        using var control = new ControlViewModel(session, haptics, new TestDispatcher());
        using var settings = new SettingsViewModel(session, new InMemorySettingsStore(), new TestDispatcher());
        var router = new KeyRouter(control, settings) { IsActive = true };

        Assert.True(router.TryHandle(RemoteKey.Right, false));

        Assert.Equal(AppResources.Get("Feedback_NotConnected"), control.Feedback);
        Assert.Equal(1, haptics.Failures);
    }

    // ---- settings and keep awake

    [Fact]
    public async Task Settings_persist_and_default_to_on()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        await using RemoteSession session = ServerRig.NewSession();
        var store = new InMemorySettingsStore();
        using (var first = new SettingsViewModel(session, store, new TestDispatcher()))
        {
            Assert.True(first.VolumeKeysEnabled);
            Assert.True(first.KeepScreenOn);
            first.VolumeKeysEnabled = false;
            first.KeepScreenOn = false;
        }

        using var second = new SettingsViewModel(session, store, new TestDispatcher());
        Assert.False(second.VolumeKeysEnabled);
        Assert.False(second.KeepScreenOn);
    }

    [Fact]
    public async Task The_screen_stays_on_only_while_connected_and_only_when_the_option_is_on()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairedServer server = await rig.PairAsync();
        await using RemoteSession session = ServerRig.NewSession();
        using var settings = new SettingsViewModel(session, new InMemorySettingsStore(), new TestDispatcher());
        var keepAwake = new RecordingKeepAwake();
        using var coordinator = new KeepAwakeCoordinator(session, settings, keepAwake);
        Assert.False(keepAwake.Current);

        await session.UseAsync(server);
        await Wait.ConnectedAsync(session);
        await Wait.UntilAsync(h => session.StateChanged += _ => h(), _ => { }, () => keepAwake.Current, v => v, null, "screen on");

        settings.KeepScreenOn = false;
        Assert.False(keepAwake.Current);
        settings.KeepScreenOn = true;
        Assert.True(keepAwake.Current);

        await rig.StopAsync();
        await Wait.StateAsync(session, s => s.Status == ConnectionStatus.Reconnecting, "reconnecting");
        await Wait.UntilAsync(h => session.StateChanged += _ => h(), _ => { }, () => keepAwake.Current, v => !v, null, "screen free again");
    }

    [Fact]
    public async Task The_screen_state_is_applied_again_on_request_because_the_first_time_is_before_the_app_has_a_window()
    {
        await using RemoteSession session = ServerRig.NewSession();
        using var settings = new SettingsViewModel(session, new InMemorySettingsStore(), new TestDispatcher());
        var keepAwake = new RecordingKeepAwake();
        using var coordinator = new KeepAwakeCoordinator(session, settings, keepAwake);
        int before = keepAwake.Calls.Count;

        coordinator.Apply();

        Assert.Equal(before + 1, keepAwake.Calls.Count);
        Assert.Equal(settings.ShouldKeepAwake, keepAwake.Calls[^1]);
    }

    [Fact]
    public async Task Forgetting_the_server_from_settings_returns_to_the_unpaired_state()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairedServer server = await rig.PairAsync();
        await using RemoteSession session = ServerRig.NewSession();
        using var settings = new SettingsViewModel(session, new InMemorySettingsStore(), new TestDispatcher());
        Assert.False(settings.ForgetCommand.CanExecute(null));
        await session.UseAsync(server);
        await Wait.ConnectedAsync(session);
        await Wait.PropertyAsync(settings, () => settings.IsPaired, v => v, "paired");
        Assert.Equal("Test PfC", settings.ServerName);

        await settings.ForgetCommand.ExecuteAsync(null);

        Assert.Null(session.Server);
        await Wait.PropertyAsync(settings, () => settings.IsPaired, v => !v, "unpaired");
    }

    // ---- strings

    [Theory]
    [InlineData("nl")]
    [InlineData("de")]
    [InlineData("fr")]
    public void Every_english_string_has_a_translation_with_the_same_placeholders(string language)
    {
        ResourceManager rm = AppResources.ResourceManager;
        var neutral = rm.GetResourceSet(CultureInfo.InvariantCulture, true, false)!;
        var translated = rm.GetResourceSet(new CultureInfo(language), true, false)!;
        Assert.NotNull(translated);

        var english = neutral.Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        var other = translated.Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        Assert.True(english.Count > 60);
        Assert.Empty(english.Keys.Except(other.Keys));
        Assert.Empty(other.Keys.Except(english.Keys));
        foreach ((string key, string en) in english)
        {
            Assert.Equal(Placeholders(en), Placeholders(other[key]));
            Assert.False(string.IsNullOrWhiteSpace(other[key]), key);
        }

        static string Placeholders(string s) => string.Join(",", Regex.Matches(s, @"\{\d+\}").Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public void The_language_follows_the_culture()
    {
        CultureInfo? before = AppResources.Culture;
        try
        {
            AppResources.Culture = new CultureInfo("nl");
            Assert.Equal("VOLGENDE", AppResources.Get("Control_Next"));
            Assert.Equal("Volgende: V2", AppResources.Format("Control_NextPrefix", "V2"));
            AppResources.Culture = new CultureInfo("en");
            Assert.Equal("NEXT", AppResources.Get("Control_Next"));
            AppResources.Culture = new CultureInfo("de-AT"); // a regional variant uses the language
            Assert.Equal("WEITER", AppResources.Get("Control_Next"));
            AppResources.Culture = new CultureInfo("fr-CH");
            Assert.Equal("SUIVANT", AppResources.Get("Control_Next"));
            AppResources.Culture = new CultureInfo("es"); // no Spanish: falls back to English
            Assert.Equal("NEXT", AppResources.Get("Control_Next"));
            Assert.Equal("[No_Such_Key]", AppResources.Get("No_Such_Key"));
        }
        finally
        {
            AppResources.Culture = before;
        }
    }
}
