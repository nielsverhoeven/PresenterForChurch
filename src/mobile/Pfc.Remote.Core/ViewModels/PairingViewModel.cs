// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Contracts;

namespace Pfc.Remote.Core;

/// <summary>The pairing screen: servers found on the network, manual address and code, QR text from the scanner.</summary>
public sealed partial class PairingViewModel : ObservableObject, IDisposable
{
    private readonly RemoteSession _session;
    private readonly PairingClient _client;
    private readonly IServiceDiscovery _discovery;
    private readonly IUiDispatcher _dispatcher;
    private readonly Action _discoveryChanged;
    private readonly Action<RemoteState> _stateChanged;
    private CancellationTokenSource? _attempt;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    private string _address = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    private string _code = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private DiscoveredServer? _selectedServer;

    [ObservableProperty]
    private string _errorText = string.Empty;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private PairingFailure? _failure;

    [ObservableProperty]
    private string _noticeText = string.Empty;

    [ObservableProperty]
    private bool _hasNotice;

    [ObservableProperty]
    private bool _hasServers;

    [ObservableProperty]
    private bool _noServers = true;

    /// <summary>Creates the view model.</summary>
    /// <param name="session">Receives the pairing.</param>
    /// <param name="client">Performs the pairing.</param>
    /// <param name="discovery">mDNS discovery of the platform.</param>
    /// <param name="dispatcher">UI-thread dispatcher.</param>
    /// <param name="canScanQr">Whether the platform can scan QR codes (the camera and a scanner exist).</param>
    public PairingViewModel(RemoteSession session, PairingClient client, IServiceDiscovery discovery, IUiDispatcher dispatcher, bool canScanQr)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(dispatcher);
        _session = session;
        _client = client;
        _discovery = discovery;
        _dispatcher = dispatcher;
        CanScanQr = canScanQr;
        _discoveryChanged = () => _dispatcher.Post(RefreshServers);
        _stateChanged = state => _dispatcher.Post(() => ShowNotice(state));
        _discovery.Changed += _discoveryChanged;
        _session.StateChanged += _stateChanged;
        RefreshServers();
        ShowNotice(_session.State);
    }

    /// <summary>The servers found on the network.</summary>
    public ObservableCollection<DiscoveredServer> Servers { get; } = [];

    /// <summary>True when the "Scan QR" button should be offered.</summary>
    public bool CanScanQr { get; }

    /// <summary>Raised after a successful pairing (the session is already connecting).</summary>
    public event Action<PairedServer>? Paired;

    /// <summary>Start searching (page appears).</summary>
    public void StartDiscovery()
    {
        _discovery.StartSearching();
        RefreshServers();
    }

    /// <summary>Stop searching (page disappears).</summary>
    public void StopDiscovery() => _discovery.StopSearching();

    partial void OnSelectedServerChanged(DiscoveredServer? value)
    {
        if (value is not null)
        {
            Address = value.Address;
        }
    }

    private bool CanConnect() => !IsBusy && ServerAddress.TryParse(Address, out _, out _)
        && PairingProof.IsValidCode(new string(Code.Where(char.IsAsciiDigit).ToArray()));

    /// <summary>Pairs with the typed address and code.</summary>
    [RelayCommand(CanExecute = nameof(CanConnect))]
    private Task ConnectAsync() => PairAsync(ct => _client.PairWithCodeAsync(Address, Code, ct));

    /// <summary>Pairs with the text of a scanned QR code. Safe to call from the scanner callback; ignored while busy.</summary>
    public Task PairWithQrAsync(string qrPayload)
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }

        return PairAsync(ct => _client.PairWithQrAsync(qrPayload, ct));
    }

    private async Task PairAsync(Func<CancellationToken, Task<PairedServer>> pair)
    {
        _attempt?.Dispose();
        _attempt = new CancellationTokenSource();
        IsBusy = true;
        ClearError();
        try
        {
            PairedServer server = await pair(_attempt.Token).ConfigureAwait(false);
            await _session.UseAsync(server).ConfigureAwait(false);
            _dispatcher.Post(() =>
            {
                Code = string.Empty;
                Paired?.Invoke(server);
            });
        }
        catch (PairingException ex)
        {
            _dispatcher.Post(() => ShowError(ex));
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _dispatcher.Post(() => IsBusy = false);
        }
    }

    /// <summary>Cancels a pairing attempt in progress.</summary>
    public void Cancel() => _attempt?.Cancel();

    private void ShowError(PairingException ex)
    {
        Failure = ex.Failure;
        ErrorText = Describe(ex);
        HasError = true;
    }

    private void ClearError()
    {
        _dispatcher.Post(() =>
        {
            Failure = null;
            ErrorText = string.Empty;
            HasError = false;
        });
    }

    /// <summary>The localised message for a pairing error.</summary>
    public static string Describe(PairingException ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        return ex.Failure switch
        {
            PairingFailure.InvalidQr => AppResources.Get("Err_InvalidQr"),
            PairingFailure.InvalidAddress => AppResources.Get("Err_InvalidAddress"),
            PairingFailure.InvalidCode => AppResources.Get("Err_InvalidCode"),
            PairingFailure.Unreachable => AppResources.Get("Err_Unreachable"),
            PairingFailure.ProofInvalid => AppResources.Get("Err_ProofInvalid"),
            PairingFailure.PinMismatch => AppResources.Get("Err_PinMismatch"),
            PairingFailure.WrongCode => AppResources.Get("Err_WrongCode"),
            PairingFailure.RateLimited => AppResources.Format("Err_RateLimited", ex.RetryAfterSeconds ?? 60),
            PairingFailure.NotOpen => AppResources.Get("Err_NotOpen"),
            PairingFailure.Refused => AppResources.Get("Err_Refused"),
            PairingFailure.Timeout => AppResources.Get("Err_Timeout"),
            _ => AppResources.Get("Err_Unexpected"),
        };
    }

    private void RefreshServers()
    {
        IReadOnlyList<DiscoveredServer> found = _discovery.Servers;
        bool same = found.Count == Servers.Count;
        for (int i = 0; same && i < found.Count; i++)
        {
            same = Servers[i] == found[i];
        }

        if (!same)
        {
            Servers.Clear();
            foreach (DiscoveredServer s in found)
            {
                Servers.Add(s);
            }
        }

        HasServers = Servers.Count > 0;
        NoServers = !HasServers;
    }

    // Tells the user why they are back on this screen (revoked device, changed certificate).
    private void ShowNotice(RemoteState state)
    {
        string text = state.Status switch
        {
            ConnectionStatus.Revoked => AppResources.Get("Status_Revoked"),
            ConnectionStatus.CertificateRejected => AppResources.Get("Status_CertificateRejected"),
            _ => string.Empty,
        };
        if (text.Length > 0 || state.Status == ConnectionStatus.NotPaired)
        {
            NoticeText = text.Length > 0 ? text : NoticeText;
            HasNotice = NoticeText.Length > 0;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _discovery.Changed -= _discoveryChanged;
        _session.StateChanged -= _stateChanged;
        _attempt?.Dispose();
        GC.SuppressFinalize(this);
    }
}
