// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;

namespace Pfc.Desktop.ViewModels;

/// <summary>The "Central library" group of the settings. Self-contained, so that another settings layout can host it.</summary>
public sealed partial class CentralSyncViewModel : ObservableObject, IDisposable
{
    private readonly ISyncHost _host;
    private readonly IUiDispatcher _ui;
    private bool _refreshing;

    [ObservableProperty]
    private string _serverAddress = string.Empty;

    [ObservableProperty]
    private string _enrolmentCode = string.Empty;

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _canWrite;

    [ObservableProperty]
    private bool _syncOnStart = true;

    [ObservableProperty]
    private bool _pushChanges;

    [ObservableProperty]
    private string _connectedText = string.Empty;

    [ObservableProperty]
    private string _resultText = string.Empty;

    [ObservableProperty]
    private string _conflictText = string.Empty;

    [ObservableProperty]
    private string _errorText = string.Empty;

    /// <summary>The preferred language of the church, as the server gave it; null when there is none.</summary>
    [ObservableProperty]
    private string? _preferredLanguage;

    /// <summary>Creates the view model and follows the host.</summary>
    public CentralSyncViewModel(ISyncHost host, IUiDispatcher ui)
    {
        _host = host;
        _ui = ui;
        _host.Changed += OnHostChanged;
        Refresh();
    }

    /// <summary>False when this run of the application cannot sync.</summary>
    public bool IsAvailable => _host.IsAvailable;

    /// <summary>Connects and syncs once.</summary>
    [RelayCommand]
    private async Task ConnectAsync()
    {
        if (IsBusy || string.IsNullOrWhiteSpace(ServerAddress) || string.IsNullOrWhiteSpace(EnrolmentCode))
        {
            ErrorText = IsBusy ? ErrorText : Loc.Get("Central.NeedAddressAndCode");
            return;
        }

        if (await RunAsync(() => _host.ConnectAsync(ServerAddress.Trim(), EnrolmentCode.Trim())))
        {
            _ui.Post(() => EnrolmentCode = string.Empty);
            await RunAsync(() => _host.SyncNowAsync());
        }
    }

    /// <summary>Syncs now.</summary>
    [RelayCommand]
    private Task SyncNowAsync() => IsBusy ? Task.CompletedTask : RunAsync(() => _host.SyncNowAsync());

    /// <summary>Forgets the server.</summary>
    [RelayCommand]
    private async Task DisconnectAsync() => await RunAsync(() => _host.DisconnectAsync());

    partial void OnSyncOnStartChanged(bool value)
    {
        if (!_refreshing)
        {
            _ = RunAsync(() => _host.SetSyncOnStartAsync(value), busy: false);
        }
    }

    partial void OnPushChangesChanged(bool value)
    {
        if (!_refreshing)
        {
            _ = RunAsync(() => _host.SetPushChangesAsync(value), busy: false);
        }
    }

    private async Task<bool> RunAsync(Func<Task> action, bool busy = true)
    {
        ErrorText = string.Empty;
        if (busy)
        {
            IsBusy = true;
        }

        try
        {
            await action().ConfigureAwait(false);
            return true;
        }
#pragma warning disable CA1031 // whatever goes wrong with the server or the library is shown, never thrown into the UI
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _ui.Post(() => ErrorText = Loc.Format("Central.Failed", ex.Message));
            return false;
        }
        finally
        {
            _ui.Post(Refresh);
        }
    }

    private void OnHostChanged() => _ui.Post(Refresh);

    private void Refresh()
    {
        SyncStatus s = _host.Status;
        _refreshing = true;
        try
        {
            IsConnected = s.Connected;
            IsBusy = s.Syncing;
            CanWrite = s.CanWrite;
            SyncOnStart = s.SyncOnStart;
            PushChanges = s.PushChanges;
            PreferredLanguage = s.PreferredLanguage;
        }
        finally
        {
            _refreshing = false;
        }

        ConnectedText = s.Connected ? Loc.Format("Central.ConnectedTo", s.ServerName ?? string.Empty) : string.Empty;
        ResultText = !s.Connected ? string.Empty
            : s.Syncing ? Loc.Get("Central.Syncing")
            : s.Last is { } l ? Describe(l)
            : Loc.Get("Central.NeverSynced");
        ConflictText = s is { Connected: true, Last.Conflicts: > 0 } ? Loc.Format("Central.Conflicts", s.Last.Conflicts) : string.Empty;
    }

    private static string Describe(SyncSummary s)
    {
        string at = s.At.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        string text = s.Error is { } error
            ? Loc.Format("Central.LastFailed", at, error)
            : Loc.Format("Central.LastResult", at, s.Received, s.Removed, s.Sent);
        if (s.Skipped > 0)
        {
            text += " " + Loc.Format("Central.Skipped", s.Skipped);
        }

        return s.Details is { Count: > 0 } lines ? text + "\n" + string.Join('\n', lines) : text;
    }

    /// <inheritdoc />
    public void Dispose() => _host.Changed -= OnHostChanged;
}
