// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;

namespace Pfc.Desktop.ViewModels;

/// <summary>A paired device in the list.</summary>
public sealed partial class DeviceRowViewModel : ObservableObject
{
    private readonly Func<DeviceRowViewModel, Task> _revoke;

    /// <summary>Creates the row.</summary>
    public DeviceRowViewModel(RemoteDevice device, bool connected, TimeProvider time, Func<DeviceRowViewModel, Task> revoke)
    {
        Device = device;
        IsConnected = connected;
        _revoke = revoke;
        LastSeen = device.LastSeenAt is { } seen
            ? seen.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : Loc.Get("Remote.NeverSeen");
        _ = time;
    }

    /// <summary>The device.</summary>
    public RemoteDevice Device { get; }

    /// <summary>Name.</summary>
    public string Name => Device.Name;

    /// <summary>Role text.</summary>
    public string RoleText => Loc.Get("Role." + Device.Role);

    /// <summary>Last seen text.</summary>
    public string LastSeen { get; }

    /// <summary>True while connected.</summary>
    public bool IsConnected { get; }

    /// <summary>True when the device can still connect.</summary>
    public bool IsActive => Device.IsActive;

    /// <summary>Status text: connected, paired or revoked.</summary>
    public string StatusText => Loc.Get(!Device.IsActive ? "Remote.Revoked" : IsConnected ? "Remote.Connected" : "Remote.StatusPaired");

    /// <summary>Revokes the device.</summary>
    [RelayCommand]
    private Task RevokeAsync() => _revoke(this);
}

/// <summary>The "Remote devices" screen.</summary>
public sealed partial class RemoteViewModel : ObservableObject, IScreenViewModel, IDisposable
{
    private readonly IRemoteHost _host;
    private readonly TimeProvider _time;
    private readonly IUiDispatcher _ui;
    private readonly Action<Exception> _onError;
    private readonly Action _changed;
    private PairingOffer? _offer;

    [ObservableProperty]
    private string _code = string.Empty;

    [ObservableProperty]
    private string _countdown = string.Empty;

    [ObservableProperty]
    private Bitmap? _qr;

    [ObservableProperty]
    private bool _pairing;

    [ObservableProperty]
    private bool _expired;

    [ObservableProperty]
    private string _payload = string.Empty;

    [ObservableProperty]
    private Choice<RemoteRole> _selectedRole;

    [ObservableProperty]
    private string _serverLine = string.Empty;

    /// <summary>Creates the screen. Call <see cref="RefreshAsync"/> next.</summary>
    public RemoteViewModel(IRemoteHost host, TimeProvider time, IUiDispatcher ui, Action<Exception> onError)
    {
        _host = host;
        _time = time;
        _ui = ui;
        _onError = onError;
        RoleOptions =
        [
            new(RemoteRole.Remote, Loc.Get("Role.Remote")),
            new(RemoteRole.Operator, Loc.Get("Role.Operator")),
            new(RemoteRole.StageViewer, Loc.Get("Role.StageViewer")),
        ];
        _selectedRole = RoleOptions[0];
        _changed = () => _ = RefreshAsync();
        host.Changed += _changed;
    }

    /// <inheritdoc />
    public event Action? CloseRequested;

    /// <summary>The roles a new device can get.</summary>
    public IReadOnlyList<Choice<RemoteRole>> RoleOptions { get; }

    /// <summary>Paired devices.</summary>
    public ObservableCollection<DeviceRowViewModel> Devices { get; } = [];

    /// <summary>Clients connected right now.</summary>
    public ObservableCollection<string> Connected { get; } = [];

    /// <summary>Pairing attempts per address ("pairing attempts from 192.0.2.7: ...").</summary>
    public ObservableCollection<string> Attempts { get; } = [];

    /// <summary>The code with a space in the middle ("123 456").</summary>
    public string CodeDisplay => Code.Length == 6 ? Code[..3] + " " + Code[3..] : Code;

    partial void OnCodeChanged(string value) => OnPropertyChanged(nameof(CodeDisplay));

    /// <summary>Reads the paired devices and connected clients.</summary>
    public async Task RefreshAsync()
    {
        try
        {
            IReadOnlyList<RemoteDevice> devices = await _host.GetPairedDevicesAsync().ConfigureAwait(false);
            IReadOnlyList<ConnectedClient> clients = _host.ConnectedClients;
            IReadOnlyList<RemotePairingAttempt> attempts = _host.PairingAttempts;
            string serverLine = _host.ListeningOn is { Length: > 0 } on ? Loc.Format("Remote.Listening", on) : _host.StatusMessage ?? Loc.Get("Remote.NoServer");
            _ui.Post(() =>
            {
                ServerLine = serverLine;
                Devices.Clear();
                foreach (RemoteDevice d in devices.OrderBy(d => d.RevokedAt is not null).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    Devices.Add(new DeviceRowViewModel(d, clients.Any(c => c.DeviceId == d.Id), _time, RevokeAsync));
                }

                Connected.Clear();
                foreach (ConnectedClient c in clients)
                {
                    Connected.Add(Loc.Format("Remote.ClientLine", c.Name, Loc.Get("Role." + c.Role)));
                }

                Attempts.Clear();
                foreach (RemotePairingAttempt a in attempts)
                {
                    Attempts.Add(Loc.Format("Remote.AttemptLine", a.Address, a.Requests, a.WrongCodes, a.Blocked ? Loc.Get("Remote.AttemptBlocked") : string.Empty));
                }
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            _onError(ex);
        }
    }

    /// <summary>Starts a pairing: shows the code, its countdown and the QR code.</summary>
    [RelayCommand]
    private async Task PairAsync()
    {
        try
        {
            PairingOffer offer = await _host.BeginPairingAsync(SelectedRole.Value).ConfigureAwait(false);
            _ui.Post(() => ShowOffer(offer));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            _ui.Post(() =>
            {
                Pairing = false;
                Expired = false;
                Code = string.Empty;
                Countdown = Loc.Get("Remote.NoServer");
            });
            _onError(ex);
        }
    }

    /// <summary>Shows a pairing offer.</summary>
    public void ShowOffer(PairingOffer offer)
    {
        _offer = offer;
        Code = offer.Code;
        Payload = offer.QrPayload;
        Qr = QrImage.Create(offer.QrPayload);
        Pairing = true;
        Expired = false;
        Tick();
    }

    /// <summary>Updates the countdown (called once a second by a UI timer).</summary>
    public void Tick()
    {
        if (_offer is null)
        {
            return;
        }

        TimeSpan left = _offer.ExpiresAt - _time.GetUtcNow();
        if (left <= TimeSpan.Zero)
        {
            Expired = true;
            Pairing = false;
            Countdown = Loc.Get("Remote.CodeExpired");
            Code = string.Empty;
            Qr = null;
            _offer = null;
            return;
        }

        Countdown = Loc.Format("Remote.ExpiresIn", ((int)left.TotalMinutes).ToString(CultureInfo.InvariantCulture), left.Seconds.ToString("00", CultureInfo.InvariantCulture));
    }

    /// <summary>Cancels the running pairing.</summary>
    [RelayCommand]
    private async Task CancelPairingAsync()
    {
        _offer = null;
        Pairing = false;
        Code = string.Empty;
        Qr = null;
        Countdown = string.Empty;
        await _host.CancelPairingAsync();
    }

    private async Task RevokeAsync(DeviceRowViewModel row)
    {
        try
        {
            await _host.RevokeAsync(row.Device.Id).ConfigureAwait(false);
            await RefreshAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            _onError(ex);
        }
    }

    /// <summary>Closes the screen.</summary>
    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();

    /// <inheritdoc />
    public void Dispose() => _host.Changed -= _changed;
}
