// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;

namespace Pfc.Desktop.ViewModels;

/// <summary>One output in the list of the Outputs screen.</summary>
public sealed record OutputRowViewModel(OutputInfo Info)
{
    /// <summary>Name.</summary>
    public string Name => Info.Name;

    /// <summary>Display or NDI.</summary>
    public string KindText => Loc.Get(Info.Kind == OutputKind.Ndi ? "Outputs.KindNdi" : "Outputs.KindDisplay");

    /// <summary>Output profile text.</summary>
    public string ProfileText => Loc.Get("Output." + Info.Profile);

    /// <summary>"1920×1080 @ 30".</summary>
    public string Format => string.Create(CultureInfo.InvariantCulture, $"{Info.Width}×{Info.Height} @ {Info.FrameRate:0.##}");

    /// <summary>State text.</summary>
    public string StateText => Loc.Get("OutputState." + Info.State);

    /// <summary>State colour class.</summary>
    public StatusLevel Level => Info.State switch
    {
        OutputState.Ok => StatusLevel.Green,
        OutputState.Warning => StatusLevel.Orange,
        OutputState.Error => StatusLevel.Red,
        _ => StatusLevel.Grey,
    };

    /// <summary>Message of the output, or empty.</summary>
    public string Message => Info.Message ?? string.Empty;
}

/// <summary>The "Outputs" screen.</summary>
public sealed partial class OutputsViewModel : ObservableObject, IScreenViewModel, IDisposable
{
    private readonly IOutputHost _host;
    private readonly IUiDispatcher _ui;
    private readonly Action<Exception> _onError;
    private readonly Action _changed;
    private readonly Action _audienceClosed;

    [ObservableProperty]
    private bool _ndiMissing;

    [ObservableProperty]
    private string _ndiMessage = string.Empty;

    [ObservableProperty]
    private MonitorInfo? _selectedMonitor;

    [ObservableProperty]
    private Choice<string> _transition;

    [ObservableProperty]
    private string _applyStatus = string.Empty;

    /// <summary>Creates the screen.</summary>
    public OutputsViewModel(IOutputHost host, UiPreferences prefs, IFilePicker picker, IUiDispatcher ui, Action<Exception> onError)
    {
        _host = host;
        Prefs = prefs;
        Picker = picker;
        _ui = ui;
        _onError = onError;
        _transition = TransitionOptions.First(o => o.Value == prefs.DefaultTransition);
        _changed = () => _ui.Post(Refresh);
        host.Changed += _changed;
        _audienceClosed = () => _ui.Post(() =>
        {
            // The engine closed the audience window: it is off, whatever an edit that still waits here was based on.
            if (_beforeEdits is { } before)
            {
                _beforeEdits = before with { AudienceScreenEnabled = false };
                OnPropertyChanged(nameof(HasPendingChanges));
            }
        });
        host.AudienceScreenClosed += _audienceClosed;
        _prefsChanged = (_, e) => OnPrefsChanged(e.PropertyName);
        prefs.PropertyChanged += _prefsChanged;
        ReloadMonitors();
        Refresh();
    }

    private readonly System.ComponentModel.PropertyChangedEventHandler _prefsChanged;

    /// <inheritdoc />
    public event Action? CloseRequested;

    /// <summary>The preferences that hold the output settings.</summary>
    public UiPreferences Prefs { get; }

    /// <summary>The file picker (logo image).</summary>
    public IFilePicker Picker { get; }

    /// <summary>The outputs.</summary>
    public ObservableCollection<OutputRowViewModel> Rows { get; } = [];

    /// <summary>The monitors.</summary>
    public ObservableCollection<MonitorInfo> Monitors { get; } = [];

    /// <summary>Transition options.</summary>
    public IReadOnlyList<Choice<string>> TransitionOptions { get; } = Options.Transitions();

    /// <summary>The numbers of song lines to choose from.</summary>
    public IReadOnlyList<Choice<int?>> SongLineOptions { get; } = Options.SongLineCounts();

    /// <summary>Song lines at a time on the audience output. Applies at once: what is live stays, the next click uses it.</summary>
    public Choice<int?>? AudienceLines
    {
        get => LinesChoice(Prefs.SongLinesAudience);
        set => SetLines(value, v => Prefs.SongLinesAudience = v);
    }

    /// <summary>Song lines at a time on the stream output (applies at once).</summary>
    public Choice<int?>? StreamLines
    {
        get => LinesChoice(Prefs.SongLinesStream);
        set => SetLines(value, v => Prefs.SongLinesStream = v);
    }

    /// <summary>Song lines at a time on the stage output (applies at once).</summary>
    public Choice<int?>? StageLines
    {
        get => LinesChoice(Prefs.SongLinesStage);
        set => SetLines(value, v => Prefs.SongLinesStage = v);
    }

    private Choice<int?> LinesChoice(int? value) => SongLineOptions.First(o => o.Value == value);

    // A combo box that is being taken down hands over null: that is not a choice.
    private static void SetLines(Choice<int?>? choice, Action<int?> store)
    {
        if (choice is not null)
        {
            store(choice.Value);
        }
    }

    /// <summary>True when there are no outputs to list.</summary>
    public bool IsEmpty => Rows.Count == 0;

    /// <summary>True when the operator chose a monitor; the audience screen cannot be switched on before.</summary>
    public bool HasMonitor => SelectedMonitor is not null;

    /// <summary>
    /// The monitor suggested while none is chosen: the first one that is not the primary (the operator's own screen).
    /// It is only a suggestion; nothing opens before the operator accepts it or picks another monitor.
    /// </summary>
    public MonitorInfo? SuggestedMonitor => SelectedMonitor is null ? Monitors.FirstOrDefault(m => !m.IsPrimary) : null;

    /// <summary>True while a suggestion is on offer.</summary>
    public bool HasSuggestion => SuggestedMonitor is not null;

    /// <summary>Text of the suggestion.</summary>
    public string SuggestionText => SuggestedMonitor is { } m ? Loc.Format("Outputs.MonitorSuggestion", m.Name, m.Width, m.Height) : string.Empty;

    /// <summary>True when no logo image is configured (the Logo button then shows the plain background).</summary>
    public bool NoLogo => string.IsNullOrWhiteSpace(Prefs.LogoImagePath);

    // ------------------------------------------------------------------ what waits for Apply

    // The output settings as they were before the first edit on this page that is not applied yet; null when nothing waits.
    private OutputSettings? _beforeEdits;
    private bool _editing;

    /// <summary>
    /// True while an edit on this page (audience screen on or off, its monitor, an NDI name) waits for Apply. The preferences
    /// hold the new values at once, as in version 0.1; the engine gets them on Apply (or at the next start).
    /// </summary>
    public bool HasPendingChanges => _beforeEdits is { } before && OutputPart(before) != OutputPart(Prefs.ToOutputSettings());

    /// <summary>Whether the audience screen is on (waits for Apply).</summary>
    public bool AudienceEnabled
    {
        get => Prefs.AudienceScreenEnabled;
        set => Edit(() => Prefs.AudienceScreenEnabled = value);
    }

    /// <summary>NDI name of the audience output (waits for Apply).</summary>
    public string AudienceNdiName
    {
        get => Prefs.AudienceNdiName;
        set => Edit(() => Prefs.AudienceNdiName = value ?? string.Empty);
    }

    /// <summary>NDI name of the stream output (waits for Apply).</summary>
    public string StreamNdiName
    {
        get => Prefs.StreamNdiName;
        set => Edit(() => Prefs.StreamNdiName = value ?? string.Empty);
    }

    /// <summary>NDI name of the stage output (waits for Apply).</summary>
    public string StageNdiName
    {
        get => Prefs.StageNdiName;
        set => Edit(() => Prefs.StageNdiName = value ?? string.Empty);
    }

    /// <summary>
    /// The settings to hand to the host when something that applies at once changed (transition, logo): the current
    /// preferences, but with the output part as it was before the edits that still wait for Apply. So a new fade duration
    /// never switches the audience screen on behind the operator's back.
    /// </summary>
    public OutputSettings SettingsWithoutPendingEdits()
    {
        OutputSettings now = Prefs.ToOutputSettings();
        return _beforeEdits is { } before
            ? before with { DefaultTransition = now.DefaultTransition, TransitionMilliseconds = now.TransitionMilliseconds, LogoImagePath = now.LogoImagePath }
            : now;
    }

    // An edit made on this page: remember what the outputs were before the first one.
    private void Edit(Action change)
    {
        _beforeEdits ??= Prefs.ToOutputSettings();
        _editing = true;
        try
        {
            change();
        }
        finally
        {
            _editing = false;
        }

        OnPropertyChanged(nameof(HasPendingChanges));
    }

    private static OutputSettings OutputPart(OutputSettings s) => s with { DefaultTransition = string.Empty, TransitionMilliseconds = 0, LogoImagePath = null };

    private void OnPrefsChanged(string? property)
    {
        switch (property)
        {
            case nameof(UiPreferences.LogoImagePath):
                OnPropertyChanged(nameof(NoLogo));
                return;
            case nameof(UiPreferences.SongLinesAudience):
                OnPropertyChanged(nameof(AudienceLines));
                return;
            case nameof(UiPreferences.SongLinesStream):
                OnPropertyChanged(nameof(StreamLines));
                return;
            case nameof(UiPreferences.SongLinesStage):
                OnPropertyChanged(nameof(StageLines));
                return;
            case nameof(UiPreferences.AudienceScreenEnabled):
                OnPropertyChanged(nameof(AudienceEnabled));
                RaiseMonitorState();
                break;
            case nameof(UiPreferences.AudienceNdiName):
                OnPropertyChanged(nameof(AudienceNdiName));
                break;
            case nameof(UiPreferences.StreamNdiName):
                OnPropertyChanged(nameof(StreamNdiName));
                break;
            case nameof(UiPreferences.StageNdiName):
                OnPropertyChanged(nameof(StageNdiName));
                break;
            case nameof(UiPreferences.AudienceMonitorId):
            case nameof(UiPreferences.AudienceMonitorRect):
            case nameof(UiPreferences.AudienceMonitorName):
            case nameof(UiPreferences.AudienceMonitorLayout):
                RaiseMonitorState();
                break;
            default:
                return;
        }

        // An output preference that changed outside this page (the engine closed the audience window, a button elsewhere)
        // is not an edit that waits here: what "before the edits" means moves along for that one value.
        if (!_editing && _beforeEdits is { } before)
        {
            OutputSettings now = Prefs.ToOutputSettings();
            _beforeEdits = property switch
            {
                nameof(UiPreferences.AudienceScreenEnabled) => before with { AudienceScreenEnabled = now.AudienceScreenEnabled },
                nameof(UiPreferences.AudienceMonitorId) => before with { AudienceMonitorId = now.AudienceMonitorId },
                nameof(UiPreferences.AudienceMonitorRect) => before with { AudienceMonitorRect = now.AudienceMonitorRect },
                nameof(UiPreferences.AudienceMonitorName) => before with { AudienceMonitorName = now.AudienceMonitorName },
                nameof(UiPreferences.AudienceMonitorLayout) => before with { AudienceMonitorLayout = now.AudienceMonitorLayout },
                nameof(UiPreferences.AudienceNdiName) => before with { AudienceNdiName = now.AudienceNdiName },
                nameof(UiPreferences.StreamNdiName) => before with { StreamNdiName = now.StreamNdiName },
                _ => before with { StageNdiName = now.StageNdiName },
            };
        }

        OnPropertyChanged(nameof(HasPendingChanges));
    }

    /// <summary>Reads the monitor list of the host again, keeping the chosen monitor (<see cref="MonitorInfo.Chosen"/>).</summary>
    private void ReloadMonitors()
    {
        IReadOnlyList<MonitorInfo> now = _host.GetMonitors();
        // The list is rebuilt with the stored choice kept: a list box that loses its item while the list is empty must not
        // be taken for the operator choosing "no monitor".
        _reloading = true;
        try
        {
            Monitors.Clear();
            foreach (MonitorInfo m in now)
            {
                Monitors.Add(m);
            }
        }
        finally
        {
            _reloading = false;
        }

        // No fallback to the primary monitor, and none to the stored number when the stored rectangle is gone: an
        // unplugged monitor leaves nothing selected (the stored choice stays, so the monitor is chosen again when it is back).
        MonitorInfo? chosen = MonitorInfo.Chosen(Monitors, Prefs.AudienceMonitorRect, Prefs.AudienceMonitorId, Prefs.AudienceMonitorName, Prefs.AudienceMonitorLayout);
        _reloading = true;
        try
        {
            SelectedMonitor = chosen;
        }
        finally
        {
            _reloading = false;
        }

        OnPropertyChanged(nameof(HasMonitor));
        RaiseMonitorState();
        OnPropertyChanged(nameof(SuggestedMonitor));
        OnPropertyChanged(nameof(HasSuggestion));
        OnPropertyChanged(nameof(SuggestionText));
    }

    private bool _reloading;

    /// <summary>Accepts the suggested monitor.</summary>
    [RelayCommand]
    private void UseSuggestedMonitor()
    {
        if (SuggestedMonitor is { } m)
        {
            SelectedMonitor = m;
        }
    }

    /// <summary>Starts a new engine at once (also when the engine failed and waits for its slow retry).</summary>
    [RelayCommand]
    private void RestartEngine()
    {
        _host.RestartEngine();
        ApplyStatus = Loc.Get("Outputs.EngineRestarting");
    }

    /// <summary>Reads the host again (UI thread).</summary>
    public void Refresh()
    {
        Rows.Clear();
        foreach (OutputInfo o in _host.Outputs)
        {
            Rows.Add(new OutputRowViewModel(o));
        }

        // The engine reports its monitors a moment after it started (and again after a restart).
        if (!_reloading && !Monitors.Select(Identity).SequenceEqual(_host.GetMonitors().Select(Identity)))
        {
            ReloadMonitors();
        }

        NdiMissing = !_host.Ndi.RuntimeAvailable;
        NdiMessage = _host.Ndi.Message ?? Loc.Get("Outputs.NdiMissingGuidance");
        OnPropertyChanged(nameof(IsEmpty));
    }

    private static string Identity(MonitorInfo m) => $"{m.Rect}|{m.Id}|{m.SystemName}|{m.IsPrimary}";

    /// <summary>
    /// True when a monitor was chosen earlier and is not connected now. The choice is kept: the audience screen stays
    /// asked for and opens by itself, on that monitor only, when it is back.
    /// </summary>
    public bool ChosenMonitorIsAway => SelectedMonitor is null
        && Pfc.App.AppSettings.ParseMonitor(Prefs.AudienceMonitorId, Prefs.AudienceMonitorRect, Prefs.AudienceMonitorLayout).Rect is not null;

    /// <summary>What the page says while the chosen monitor is away; the promise that the screen opens by itself only when it is switched on.</summary>
    public string MonitorAwayText => Prefs.AudienceScreenEnabled
        ? Loc.Get("Outputs.MonitorAway") + " " + Loc.Get("Outputs.MonitorAwayOpens")
        : Loc.Get("Outputs.MonitorAway");

    /// <summary>The switch works with a chosen monitor, and always for switching off (a screen that waits for a monitor that is away).</summary>
    public bool CanSwitchAudience => HasMonitor || Prefs.AudienceScreenEnabled;

    /// <summary>
    /// True when the chosen monitor is connected but was stored without what recognises it reliably (its name and the set
    /// of monitors): a choice from an earlier version, or one made before the engine reported its monitors. Nothing is
    /// filled in silently, because the monitor at the stored place may not be the one that was meant; the operator
    /// confirms it once (<see cref="ConfirmMonitorCommand"/>).
    /// </summary>
    public bool NeedsConfirmation => SelectedMonitor is { } m
        && (string.IsNullOrWhiteSpace(Prefs.AudienceMonitorLayout) || (string.IsNullOrEmpty(Prefs.AudienceMonitorName) && m.SystemName.Length > 0));

    /// <summary>Stores the name of the selected monitor and the set of monitors that is connected now.</summary>
    [RelayCommand]
    private void ConfirmMonitor()
    {
        if (SelectedMonitor is { } m)
        {
            Edit(() => StoreChoice(m));
            RaiseMonitorState();
        }
    }

    private void StoreChoice(MonitorInfo? value)
    {
        Prefs.AudienceMonitorId = value?.Id ?? string.Empty;
        Prefs.AudienceMonitorRect = value?.Rect ?? string.Empty;
        Prefs.AudienceMonitorName = value?.SystemName ?? string.Empty;
        Prefs.AudienceMonitorLayout = value is null ? string.Empty : MonitorInfo.LayoutOf(Monitors);
    }

    private void RaiseMonitorState()
    {
        OnPropertyChanged(nameof(ChosenMonitorIsAway));
        OnPropertyChanged(nameof(NeedsMonitorChoice));
        OnPropertyChanged(nameof(MonitorAwayText));
        OnPropertyChanged(nameof(CanSwitchAudience));
        OnPropertyChanged(nameof(NeedsConfirmation));
    }

    /// <summary>True when no monitor was ever chosen (or the choice was cleared): the operator has to choose one first.</summary>
    public bool NeedsMonitorChoice => SelectedMonitor is null && !ChosenMonitorIsAway;

    partial void OnSelectedMonitorChanged(MonitorInfo? value)
    {
        OnPropertyChanged(nameof(HasMonitor));
        RaiseMonitorState();
        OnPropertyChanged(nameof(SuggestedMonitor));
        OnPropertyChanged(nameof(HasSuggestion));
        OnPropertyChanged(nameof(SuggestionText));
        if (_reloading)
        {
            return;
        }

        Edit(() =>
        {
            StoreChoice(value);
            if (value is null)
            {
                Prefs.AudienceScreenEnabled = false;
            }
        });
    }

    partial void OnTransitionChanged(Choice<string> value) => Prefs.DefaultTransition = value.Value;

    /// <summary>Applies the output settings to the host.</summary>
    [RelayCommand]
    private Task ApplyAsync()
    {
        // Everything is read here, at the click and on the UI thread: an edit made while the host is busy is not sent along.
        // A monitor that was chosen and is unplugged for the moment is not "no monitor": the choice stands, the engine
        // opens nothing until exactly that monitor is back, and the operator does not have to switch the screen on again.
        bool away = Prefs.AudienceScreenEnabled && ChosenMonitorIsAway;
        bool refused = Prefs.AudienceScreenEnabled && SelectedMonitor is null && !away;
        if (refused)
        {
            // Never guess a monitor: a window that opens on the operator's own screen cannot be closed during a service.
            Prefs.AudienceScreenEnabled = false;
        }

        OutputSettings settings = Prefs.ToOutputSettings();
        OutputSettings? before = _beforeEdits;
        // From this click on nothing waits: a setting that applies at once now sends the same outputs as this Apply, whichever arrives first.
        _beforeEdits = null;
        OnPropertyChanged(nameof(HasPendingChanges));
        return Enqueue(async () =>
        {
            try
            {
                await Prefs.FlushAsync().ConfigureAwait(false);
                await _host.ApplyAsync(settings).ConfigureAwait(false);
                _ui.Post(() => ApplyStatus = Loc.Get(refused ? "Outputs.ChooseMonitorFirst" : away ? "Outputs.MonitorAwayApplied" : "Outputs.Applied"));
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                // Not applied after all: the edits wait again.
                _ui.Post(() =>
                {
                    _beforeEdits ??= before;
                    OnPropertyChanged(nameof(HasPendingChanges));
                });
                _onError(ex);
            }
        });
    }

    private readonly object _queueGate = new();
    private Task _queue = Task.CompletedTask;

    /// <summary>
    /// Hands the settings that apply at once (transition, fade duration, logo) to the host, after everything that was asked
    /// before. The output part is the one of <see cref="SettingsWithoutPendingEdits"/>, read as late as possible.
    /// </summary>
    public Task ApplyAtOnceAsync() => Enqueue(async () =>
    {
        try
        {
            await Prefs.FlushAsync().ConfigureAwait(false);
            await _host.ApplyAsync(SettingsWithoutPendingEdits()).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            _onError(ex);
            ApplyFailed?.Invoke();
        }
    });

    /// <summary>Raised when the host refused what <see cref="ApplyAtOnceAsync"/> handed over (the error itself is reported as usual).</summary>
    public event Action? ApplyFailed;

    /// <summary>Waits until everything that was handed to the host so far is done.</summary>
    public Task HostWorkDoneAsync()
    {
        lock (_queueGate)
        {
            return _queue;
        }
    }

    // One call to the host at a time, in the order of the clicks. A call that fails never stops the ones after it.
    private Task Enqueue(Func<Task> work)
    {
        lock (_queueGate)
        {
            Task previous = _queue;
            return _queue = RunAsync();

            async Task RunAsync()
            {
                await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                await work().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Picks the logo image.</summary>
    [RelayCommand]
    private async Task PickLogoAsync()
    {
        string? path = await Picker.PickFileAsync(Loc.Get("Settings.PickLogo"), ["*.png", "*.jpg", "*.jpeg"]);
        if (!string.IsNullOrEmpty(path))
        {
            Prefs.LogoImagePath = path;
        }
    }

    /// <summary>Closes the screen.</summary>
    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();

    /// <inheritdoc />
    public void Dispose()
    {
        _host.Changed -= _changed;
        _host.AudienceScreenClosed -= _audienceClosed;
        Prefs.PropertyChanged -= _prefsChanged;
    }
}
