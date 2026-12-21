// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Pfc.Remote.Core;

/// <summary>Settings: volume keys, keep-awake, forget the paired server.</summary>
public sealed partial class SettingsViewModel : SessionViewModel
{
    /// <summary>Preference key for the volume-key option.</summary>
    public const string VolumeKeysKey = "volumeKeys";

    /// <summary>Preference key for the keep-awake option.</summary>
    public const string KeepAwakeKey = "keepAwake";

    private readonly ISettingsStore _settings;

    [ObservableProperty]
    private bool _volumeKeysEnabled;

    [ObservableProperty]
    private bool _keepScreenOn;

    [ObservableProperty]
    private string _serverName = string.Empty;

    [ObservableProperty]
    private string _serverAddress = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ForgetCommand))]
    private bool _isPaired;

    /// <summary>Creates the view model; volume keys and keep-awake default to on.</summary>
    public SettingsViewModel(RemoteSession session, ISettingsStore settings, IUiDispatcher dispatcher)
        : base(session, dispatcher)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _volumeKeysEnabled = settings.GetBool(VolumeKeysKey, true);
        _keepScreenOn = settings.GetBool(KeepAwakeKey, true);
        Attach();
    }

    /// <summary>Raised when keep-awake or the connection changed, so that the platform can update the screen lock.</summary>
    public event Action? KeepAwakeChanged;

    /// <summary>True when the screen should stay on now: the option is on and the app is connected.</summary>
    public bool ShouldKeepAwake => KeepScreenOn && Session.State.Status == ConnectionStatus.Connected;

    partial void OnVolumeKeysEnabledChanged(bool value) => _settings.SetBool(VolumeKeysKey, value);

    partial void OnKeepScreenOnChanged(bool value)
    {
        _settings.SetBool(KeepAwakeKey, value);
        KeepAwakeChanged?.Invoke();
    }

    /// <summary>Disconnects and deletes the token and the pin; the app returns to pairing.</summary>
    [RelayCommand(CanExecute = nameof(IsPaired))]
    private Task ForgetAsync() => Session.ForgetAsync();

    /// <inheritdoc />
    protected override void Apply(RemoteState state)
    {
        PairedServer? server = Session.Server;
        IsPaired = server is not null;
        ServerName = server?.Name ?? string.Empty;
        ServerAddress = server?.Address ?? string.Empty;
        KeepAwakeChanged?.Invoke();
    }
}
