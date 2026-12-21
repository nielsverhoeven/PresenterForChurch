// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Contracts;
using Pfc.Server;

namespace Pfc.Remote.Core.Tests;

/// <summary>Findings of the security review that concern the phone: crashes on hostile input, storage failures, unknown tokens.</summary>
public sealed class HardeningTests
{
    private sealed class ThrowingStore : ISecureStore
    {
        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);

        public Task SetAsync(string key, string value, CancellationToken cancellationToken = default) => throw new InvalidOperationException("keystore unavailable");

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task A_storage_failure_while_pairing_becomes_an_unexpected_error_and_never_escapes()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairingOffer offer = rig.Offer();
        await using var session = new RemoteSession(new ThrowingStore(), new DeviceIdentity("Phone", Platforms.Android), _ => ServerRig.Fast());
        using var vm = new PairingViewModel(session, new PairingClient(new DeviceIdentity("Phone", Platforms.Android), TimeSpan.FromSeconds(5)),
            new FakeDiscovery(), new ImmediateDispatcher(), canScanQr: true);

        await vm.PairWithQrAsync(offer.QrPayload);

        Assert.True(vm.HasError);
        Assert.Equal(PairingFailure.Unexpected, vm.Failure);
        Assert.False(vm.IsBusy);
        Assert.False(vm.HasCheckCode);
        Assert.Null(session.Server);
    }

    [Fact]
    public async Task The_check_code_is_shown_while_waiting_and_cleared_afterwards()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        PairingRequest? request = null;
        await using ServerRig rig = await ServerRig.StartAsync(o => o.PairingApprover = async (r, _) =>
        {
            request = r;
            asked.SetResult();
            return await gate.Task;
        });
        PairingOffer offer = rig.Offer();
        await using var session = ServerRig.NewSession();
        using var vm = new PairingViewModel(session, new PairingClient(new DeviceIdentity("Phone", Platforms.Android), TimeSpan.FromSeconds(5)),
            new FakeDiscovery(), new ImmediateDispatcher(), canScanQr: true);

        Task pairing = vm.PairWithQrAsync(offer.QrPayload);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // The operator has not answered yet: the phone shows the code to compare.
        Assert.True(vm.IsBusy);
        Assert.True(vm.HasCheckCode);
        Assert.Equal(request!.CheckCode, vm.CheckCode);

        gate.SetResult(true);
        await pairing;
        Assert.False(vm.HasCheckCode);
        Assert.Equal(string.Empty, vm.CheckCode);
        Assert.NotNull(session.Server);
    }

    [Fact]
    public async Task An_unknown_token_does_not_delete_the_pairing_and_leaves_the_decision_to_the_user()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairedServer real = await rig.PairAsync();
        var unknown = real with { Token = "a-token-this-server-never-issued" };
        var store = new InMemorySecureStore();
        await using var session = new RemoteSession(store, new DeviceIdentity("Phone", Platforms.Android), _ => ServerRig.Fast());
        using var control = new ControlViewModel(session, new RecordingHaptics(), new ImmediateDispatcher());
        await session.UseAsync(unknown);

        await Wait.StateAsync(session, s => s.Status == ConnectionStatus.Unauthorized, "unauthorized");

        Assert.NotNull(session.Server);
        Assert.NotNull(await store.GetAsync(RemoteSession.StoreKey));
        await Wait.PropertyAsync(control, () => control.Banner, b => b == BannerKind.Unauthorized, "banner");
        Assert.Equal(AppResources.Get("Status_Unauthorized"), control.BannerText);
        Assert.True(control.BannerHasAction);
        Assert.False(control.CanControl);

        // Only the user's choice removes it.
        await control.BannerActionCommand.ExecuteAsync(null);
        Assert.Null(session.Server);
        Assert.Null(await store.GetAsync(RemoteSession.StoreKey));
    }

    [Fact]
    public async Task An_explicit_revoke_still_removes_the_pairing_by_itself()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairedServer paired = await rig.PairAsync();
        var store = new InMemorySecureStore();
        await using var session = new RemoteSession(store, new DeviceIdentity("Phone", Platforms.Android), _ => ServerRig.Fast());
        await session.UseAsync(paired);
        await Wait.ConnectedAsync(session);
        PairedDevice device = Assert.Single(await rig.Server.ListDevicesAsync());

        await rig.Server.RevokeDeviceAsync(device.Id);

        await Wait.StateAsync(session, s => s.Status == ConnectionStatus.Revoked, "revoked");
        await Wait.UntilAsync(h => session.PairingChanged += h, h => session.PairingChanged -= h, () => session.Server, s => s is null, null, "pairing removed");
        Assert.Null(await store.GetAsync(RemoteSession.StoreKey));
    }

    [Fact]
    public async Task The_phone_sends_its_token_with_the_upgrade_so_idle_sockets_cannot_lock_it_out()
    {
        await using ServerRig rig = await ServerRig.StartAsync(o =>
        {
            o.MaxAnonymousSockets = 2;
            o.MaxAnonymousSocketsPerAddress = 100;
            o.HelloTimeout = TimeSpan.FromMinutes(5);
        });
        PairedServer paired = await rig.PairAsync();
        using var idle1 = new System.Net.WebSockets.ClientWebSocket();
        using var idle2 = new System.Net.WebSockets.ClientWebSocket();
        foreach (System.Net.WebSockets.ClientWebSocket idle in new[] { idle1, idle2 })
        {
            new SpkiPinValidator(paired.SpkiHash).Configure(idle.Options);
            await idle.ConnectAsync(paired.WebSocketUri, CancellationToken.None);
        }

        await using var session = new RemoteSession(new InMemorySecureStore(), new DeviceIdentity("Phone", Platforms.Android), _ => ServerRig.Fast());
        await session.UseAsync(paired);

        RemoteState s = await Wait.ConnectedAsync(session);

        Assert.True(s.Synced);
    }
}
