// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.ComponentModel;
using Pfc.Desktop.Hosting;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Desktop.Services;

/// <summary>
/// The operator's preferences, stored in the library settings. Shared by the main window and the Settings screen;
/// changes are written in the background in order (<see cref="FlushAsync"/> waits for them).
/// </summary>
public sealed partial class UiPreferences : ObservableObject
{
    private readonly LibraryDatabase _db;
    private readonly Action<Exception>? _onError;
    private readonly object _gate = new();
    private Task _chain = Task.CompletedTask;
    private bool _loading;

    [ObservableProperty]
    private string _language = "en";

    [ObservableProperty]
    private bool _previewMode;

    [ObservableProperty]
    private bool _stopAtEndOfItem;

    [ObservableProperty]
    private string _gridSize = "M";

    [ObservableProperty]
    private string _ccliLicenceNumber = string.Empty;

    [ObservableProperty]
    private string _defaultTransition = "cut";

    [ObservableProperty]
    private int _transitionMilliseconds = 400;

    [ObservableProperty]
    private string _logoImagePath = string.Empty;

    [ObservableProperty]
    private bool _audienceScreenEnabled;

    [ObservableProperty]
    private string _audienceMonitorId = string.Empty;

    /// <summary>The chosen monitor's rectangle (<c>x,y,width,height</c>); empty until the operator chose a monitor.</summary>
    [ObservableProperty]
    private string _audienceMonitorRect = string.Empty;

    [ObservableProperty]
    private string _audienceNdiName = "PfC Audience";

    [ObservableProperty]
    private string _streamNdiName = "PfC Stream";

    [ObservableProperty]
    private string _stageNdiName = "PfC Stage";

    /// <summary>Creates the preferences for a library; call <see cref="LoadAsync"/> next.</summary>
    public UiPreferences(LibraryDatabase db, Action<Exception>? onError = null)
    {
        _db = db;
        _onError = onError;
    }

    /// <summary>The output part of the preferences, as the host wants it.</summary>
    public OutputSettings ToOutputSettings() => new(
        AudienceScreenEnabled,
        string.IsNullOrWhiteSpace(AudienceMonitorId) ? null : AudienceMonitorId,
        AudienceNdiName,
        StreamNdiName,
        StageNdiName,
        DefaultTransition,
        TransitionMilliseconds,
        string.IsNullOrWhiteSpace(LogoImagePath) ? null : LogoImagePath,
        string.IsNullOrWhiteSpace(AudienceMonitorRect) ? null : AudienceMonitorRect);

    /// <summary>Reads the stored values.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyDictionary<string, string> all = await _db.Settings.GetAllAsync(cancellationToken).ConfigureAwait(false);
        string Get(string key, string fallback) => all.TryGetValue(key, out string? v) ? v : fallback;
        _loading = true;
        try
        {
            Language = UiLanguages.Normalize(Get(SettingNames.Language, UiLanguages.Default));
            PreviewMode = Get(SettingNames.PreviewMode, "0") == "1";
            StopAtEndOfItem = Get(SettingNames.StopAtEnd, "0") == "1";
            GridSize = Get(SettingNames.GridSize, "M") is var g && g is "S" or "M" or "L" ? g : "M";
            CcliLicenceNumber = Get(SettingKeys.CcliLicenceNumber, string.Empty);
            DefaultTransition = Get(SettingNames.Transition, "cut") == "fade" ? "fade" : "cut";
            TransitionMilliseconds = int.TryParse(Get(SettingNames.TransitionMs, "400"), out int ms) ? Math.Clamp(ms, 50, 5000) : 400;
            LogoImagePath = Get(SettingNames.LogoPath, string.Empty);
            // Off until the operator chose a monitor: a window on the wrong screen cannot be dealt with during a service.
            AudienceScreenEnabled = Get(SettingNames.AudienceEnabled, "0") == "1";
            AudienceMonitorId = Get(SettingNames.AudienceMonitor, string.Empty);
            AudienceMonitorRect = Get(SettingNames.AudienceMonitorRect, string.Empty);
            AudienceNdiName = Get(SettingNames.NdiAudience, "PfC Audience");
            StreamNdiName = Get(SettingNames.NdiStream, "PfC Stream");
            StageNdiName = Get(SettingNames.NdiStage, "PfC Stage");
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Waits until all queued writes are done.</summary>
    public Task FlushAsync()
    {
        lock (_gate)
        {
            return _chain;
        }
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_loading || e.PropertyName is null)
        {
            return;
        }

        (string Key, string Value)? entry = e.PropertyName switch
        {
            nameof(Language) => (SettingNames.Language, Language),
            nameof(PreviewMode) => (SettingNames.PreviewMode, PreviewMode ? "1" : "0"),
            nameof(StopAtEndOfItem) => (SettingNames.StopAtEnd, StopAtEndOfItem ? "1" : "0"),
            nameof(GridSize) => (SettingNames.GridSize, GridSize),
            nameof(CcliLicenceNumber) => (SettingKeys.CcliLicenceNumber, CcliLicenceNumber.Trim()),
            nameof(DefaultTransition) => (SettingNames.Transition, DefaultTransition),
            nameof(TransitionMilliseconds) => (SettingNames.TransitionMs, TransitionMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            nameof(LogoImagePath) => (SettingNames.LogoPath, LogoImagePath),
            nameof(AudienceScreenEnabled) => (SettingNames.AudienceEnabled, AudienceScreenEnabled ? "1" : "0"),
            nameof(AudienceMonitorId) => (SettingNames.AudienceMonitor, AudienceMonitorId),
            nameof(AudienceMonitorRect) => (SettingNames.AudienceMonitorRect, AudienceMonitorRect),
            nameof(AudienceNdiName) => (SettingNames.NdiAudience, AudienceNdiName),
            nameof(StreamNdiName) => (SettingNames.NdiStream, StreamNdiName),
            nameof(StageNdiName) => (SettingNames.NdiStage, StageNdiName),
            _ => null,
        };

        if (entry is { } kv)
        {
            Queue(kv.Key, kv.Value);
        }
    }

    private void Queue(string key, string value)
    {
        lock (_gate)
        {
            _chain = _chain.ContinueWith(
                async _ =>
                {
                    try
                    {
                        if (value.Length == 0 && key is SettingNames.LogoPath or SettingNames.AudienceMonitor or SettingNames.AudienceMonitorRect or SettingKeys.CcliLicenceNumber)
                        {
                            await _db.Settings.DeleteAsync(key).ConfigureAwait(false);
                        }
                        else
                        {
                            await _db.Settings.SetAsync(key, value).ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
                    {
                        _onError?.Invoke(ex);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default).Unwrap();
        }
    }
}
