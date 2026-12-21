// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Tests;

public class CentralSyncViewModelTests
{
    private sealed class FakeSyncHost : ISyncHost
    {
        public bool IsAvailable => true;

        public SyncStatus Status { get; set; } = new();

        public List<string> Calls { get; } = [];

        public Exception? Failure { get; set; }

        public event Action? Changed;

        public event Action? LibraryChanged
        {
            add { }
            remove { }
        }

        public event Action<long>? LoadedServiceChanged
        {
            add { }
            remove { }
        }

        public void Raise() => Changed?.Invoke();

        public Task ConnectAsync(string serverAddress, string enrolmentCode, CancellationToken cancellationToken = default) =>
            Run($"connect {serverAddress} {enrolmentCode}", Status with { Connected = true, ServerName = "Example server", CanWrite = true });

        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Run("disconnect", new SyncStatus());

        public Task SyncNowAsync(CancellationToken cancellationToken = default) =>
            Run("sync", Status with { Last = new SyncSummary(DateTimeOffset.UnixEpoch, 3, 1, 2, 1, 0, null) });

        public Task SetSyncOnStartAsync(bool value, CancellationToken cancellationToken = default) =>
            Run("onstart " + value, Status with { SyncOnStart = value });

        public Task SetPushChangesAsync(bool value, CancellationToken cancellationToken = default) =>
            Run("push " + value, Status with { PushChanges = value });

        private Task Run(string call, SyncStatus next)
        {
            Calls.Add(call);
            if (Failure is { } f)
            {
                return Task.FromException(f);
            }

            Status = next;
            Raise();
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Connect_sync_settings_and_disconnect()
    {
        var host = new FakeSyncHost();
        using var vm = new CentralSyncViewModel(host, new ImmediateUiDispatcher());
        Assert.False(vm.IsConnected);

        await vm.ConnectCommand.ExecuteAsync(null);
        Assert.NotEmpty(vm.ErrorText);
        Assert.Empty(host.Calls);

        vm.ServerAddress = " https://central.example.org ";
        vm.EnrolmentCode = "code";
        await vm.ConnectCommand.ExecuteAsync(null);
        Assert.Equal(["connect https://central.example.org code", "sync"], host.Calls);
        Assert.True(vm.IsConnected);
        Assert.True(vm.CanWrite);
        Assert.Empty(vm.EnrolmentCode);
        Assert.Empty(vm.ErrorText);
        Assert.Contains("Example server", vm.ConnectedText, StringComparison.Ordinal);
        Assert.Contains("3", vm.ResultText, StringComparison.Ordinal);
        Assert.Contains("1", vm.ConflictText, StringComparison.Ordinal);

        host.Calls.Clear();
        vm.PushChanges = true;
        vm.SyncOnStart = false;
        Assert.Equal(["push True", "onstart False"], host.Calls);

        host.Status = host.Status with { Last = host.Status.Last! with { Details = ["First detail", "Second detail"] } };
        host.Raise();
        Assert.EndsWith("\nFirst detail\nSecond detail", vm.ResultText, StringComparison.Ordinal);

        host.Failure = new InvalidOperationException("no network");
        await vm.SyncNowCommand.ExecuteAsync(null);
        Assert.Contains("no network", vm.ErrorText, StringComparison.Ordinal);
        Assert.False(vm.IsBusy);

        host.Failure = null;
        await vm.DisconnectCommand.ExecuteAsync(null);
        Assert.False(vm.IsConnected);
        Assert.Empty(vm.ResultText);
    }
}
