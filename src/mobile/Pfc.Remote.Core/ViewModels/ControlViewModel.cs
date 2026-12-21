// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Contracts;

namespace Pfc.Remote.Core;

/// <summary>What the status banner says.</summary>
public enum BannerKind
{
    /// <summary>Nothing to report.</summary>
    None,

    /// <summary>The first connection attempt.</summary>
    Connecting,

    /// <summary>The connection was lost; reconnecting.</summary>
    Reconnecting,

    /// <summary>Protocol versions differ.</summary>
    UnsupportedVersion,

    /// <summary>The device was removed in PfC.</summary>
    Revoked,

    /// <summary>The server does not know this device (any more); the user decides whether to pair again.</summary>
    Unauthorized,

    /// <summary>The certificate changed.</summary>
    CertificateRejected,

    /// <summary>Connected, but the role is view-only.</summary>
    ReadOnly,
}

/// <summary>The control screen: live slide, next slide, Previous / Next, Blank, Logo, connection status.</summary>
public sealed partial class ControlViewModel : SessionViewModel
{
    private readonly IHaptics _haptics;

    // The seq a "the screen changed" message refers to: the state change that caused the conflict must not wipe the message.
    private long? _conflictSeq;

    [ObservableProperty]
    private string _itemTitle = string.Empty;

    [ObservableProperty]
    private string _liveLabel = string.Empty;

    [ObservableProperty]
    private string _liveText = string.Empty;

    [ObservableProperty]
    private string _nextLabel = string.Empty;

    [ObservableProperty]
    private string _nextText = string.Empty;

    [ObservableProperty]
    private bool _isBlank;

    [ObservableProperty]
    private bool _isLogo;

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(PreviousCommand), nameof(ToggleBlankCommand), nameof(ToggleLogoCommand))]
    private bool _canControl;

    [ObservableProperty]
    private bool _isReadOnly;

    [ObservableProperty]
    private ConnectionStatus _status;

    [ObservableProperty]
    private BannerKind _banner;

    [ObservableProperty]
    private string _bannerText = string.Empty;

    [ObservableProperty]
    private bool _showBanner;

    [ObservableProperty]
    private bool _bannerHasAction;

    [ObservableProperty]
    private string _bannerActionText = string.Empty;

    [ObservableProperty]
    private string _latencyText = string.Empty;

    [ObservableProperty]
    private string _othersText = string.Empty;

    [ObservableProperty]
    private int _otherDevices;

    [ObservableProperty]
    private string _feedback = string.Empty;

    [ObservableProperty]
    private bool _hasFeedback;

    [ObservableProperty]
    private long _seq;

    /// <summary>Creates the view model.</summary>
    public ControlViewModel(RemoteSession session, IHaptics haptics, IUiDispatcher dispatcher)
        : base(session, dispatcher)
    {
        ArgumentNullException.ThrowIfNull(haptics);
        _haptics = haptics;
        Attach();
    }

    /// <summary>Previous slide.</summary>
    [RelayCommand(CanExecute = nameof(CanControl), AllowConcurrentExecutions = true)]
    private Task PreviousAsync() => RunAsync(() => Session.PreviousAsync());

    /// <summary>Next slide.</summary>
    [RelayCommand(CanExecute = nameof(CanControl), AllowConcurrentExecutions = true)]
    private Task NextAsync() => RunAsync(() => Session.NextAsync());

    /// <summary>Blank on when off, off when on. The command itself carries an explicit on/off, never a toggle.</summary>
    [RelayCommand(CanExecute = nameof(CanControl), AllowConcurrentExecutions = true)]
    private Task ToggleBlankAsync()
    {
        bool target = !IsBlank;
        return RunAsync(() => Session.SetBlankAsync(target));
    }

    /// <summary>Logo on when off, off when on (explicit on/off on the wire).</summary>
    [RelayCommand(CanExecute = nameof(CanControl), AllowConcurrentExecutions = true)]
    private Task ToggleLogoAsync()
    {
        bool target = !IsLogo;
        return RunAsync(() => Session.SetLogoAsync(target));
    }

    /// <summary>Hardware key entry point: like the buttons, but reports why nothing happened when the buttons are disabled.</summary>
    public Task StepAsync(bool forward)
    {
        if (!CanControl)
        {
            Dispatcher.Post(() => ShowFeedback(AppResources.Get(IsReadOnly ? "Feedback_Forbidden" : "Feedback_NotConnected")));
            _haptics.Failure();
            return Task.CompletedTask;
        }

        return forward ? NextAsync() : PreviousAsync();
    }

    /// <summary>Banner action: retry (certificate or version) or pair again (revoked).</summary>
    [RelayCommand]
    private async Task BannerActionAsync()
    {
        switch (Banner)
        {
            case BannerKind.Revoked:
            case BannerKind.Unauthorized:
            case BannerKind.CertificateRejected:
                await Session.ForgetAsync().ConfigureAwait(false);
                break;
            default:
                Session.Retry();
                break;
        }
    }

    private async Task RunAsync(Func<Task<CommandOutcome>> send)
    {
        CommandOutcome outcome = await send().ConfigureAwait(false);
        Dispatcher.Post(() =>
        {
            if (outcome.IsOk)
            {
                ClearFeedback();
            }
            else
            {
                _conflictSeq = outcome.Kind == CommandResultKind.Conflict ? Math.Max(outcome.Seq, Seq) : null;
                ShowFeedback(FeedbackText.For(outcome) ?? string.Empty);
            }
        });
        if (outcome.IsOk)
        {
            _haptics.Success();
        }
        else
        {
            _haptics.Failure();
        }
    }

    private void ShowFeedback(string text)
    {
        Feedback = text;
        HasFeedback = text.Length > 0;
    }

    private void ClearFeedback()
    {
        _conflictSeq = null;
        ShowFeedback(string.Empty);
    }

    /// <inheritdoc />
    protected override void Apply(RemoteState state)
    {
        if (state.Seq != Seq && state.Synced && !(HasFeedback && _conflictSeq is { } conflictSeq && state.Seq <= conflictSeq))
        {
            ClearFeedback(); // the slide changed: what was said about the last tap is stale (but not the change the conflict is about)
        }

        Seq = state.Seq;
        Status = state.Status;
        IsConnected = state.Status == ConnectionStatus.Connected && state.Synced;
        IsReadOnly = state.IsReadOnly;
        CanControl = state.CanControl;
        IsBlank = state.Live?.Blank ?? false;
        IsLogo = state.Live?.Logo ?? false;

        LiveState? live = state.Live;
        ItemTitle = live?.ItemTitle ?? string.Empty;
        LiveLabel = live?.Label ?? string.Empty;
        LiveText = live?.ItemId is null ? AppResources.Get("Control_NothingLive") : live.Text ?? string.Empty;
        if (live?.Next is { } next)
        {
            NextLabel = AppResources.Format("Control_NextPrefix", next.Label);
            NextText = next.Text;
        }
        else
        {
            NextLabel = live?.ItemId is null ? string.Empty : AppResources.Get("Control_EndOfService");
            NextText = string.Empty;
        }

        LatencyText = state.LatencyMs is { } ms && IsConnected ? AppResources.Format("Control_Latency", ms) : string.Empty;
        int others = Math.Max(0, state.Clients.Count - 1);
        OtherDevices = others;
        OthersText = !IsConnected ? string.Empty : others switch
        {
            0 => AppResources.Get("Control_OthersNone"),
            1 => AppResources.Get("Control_OthersOne"),
            _ => AppResources.Format("Control_OthersMany", others),
        };

        (BannerKind kind, string text, string action) = Describe(state);
        Banner = kind;
        BannerText = text;
        ShowBanner = kind != BannerKind.None;
        BannerActionText = action;
        BannerHasAction = action.Length > 0;
    }

    private static (BannerKind Kind, string Text, string Action) Describe(RemoteState state) => state.Status switch
    {
        ConnectionStatus.Connecting => (BannerKind.Connecting, AppResources.Get("Status_Connecting"), string.Empty),
        ConnectionStatus.Reconnecting => (BannerKind.Reconnecting, AppResources.Get("Status_Reconnecting"), string.Empty),
        ConnectionStatus.UnsupportedVersion => (BannerKind.UnsupportedVersion, AppResources.Get(state.Version?.Direction switch
        {
            VersionDirection.ServerOlder => "Status_UnsupportedServerOlder",
            VersionDirection.ServerNewer => "Status_UnsupportedServerNewer",
            _ => "Status_UnsupportedUnknown",
        }), AppResources.Get("Status_Retry")),
        ConnectionStatus.Revoked => (BannerKind.Revoked, AppResources.Get("Status_Revoked"), AppResources.Get("Status_PairAgain")),
        ConnectionStatus.Unauthorized => (BannerKind.Unauthorized, AppResources.Get("Status_Unauthorized"), AppResources.Get("Status_PairAgain")),
        ConnectionStatus.CertificateRejected => (BannerKind.CertificateRejected, AppResources.Get("Status_CertificateRejected"), AppResources.Get("Status_PairAgain")),
        ConnectionStatus.Connected when state.IsReadOnly => (BannerKind.ReadOnly, AppResources.Get("Status_ReadOnly"), string.Empty),
        ConnectionStatus.Disconnected => (BannerKind.Reconnecting, AppResources.Get("Status_Disconnected"), string.Empty),
        ConnectionStatus.NotPaired => (BannerKind.None, string.Empty, string.Empty),
        _ => (BannerKind.None, string.Empty, string.Empty),
    };
}
