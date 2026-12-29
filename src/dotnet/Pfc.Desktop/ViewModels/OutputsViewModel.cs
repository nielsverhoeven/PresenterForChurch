// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Engine.Client;

namespace Pfc.Desktop.ViewModels;

/// <summary>One output in the list of the Outputs screen.</summary>
public sealed record OutputRowViewModel(OutputInfo Info)
{
    /// <summary>Name: the NDI source name, or for a screen the output it shows.</summary>
    public string Name => Info.Kind == OutputKind.Display ? ProfileText : Info.Name;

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
    private readonly Action<OutputProfile> _screenClosed;

    [ObservableProperty]
    private bool _ndiMissing;

    [ObservableProperty]
    private string _ndiMessage = string.Empty;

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
        Routes = [.. prefs.Routes.Select(r => new OutputRouteViewModel(this, r))];
        _screenClosed = output => _ui.Post(() => OnScreenClosed(output));
        host.ScreenClosed += _screenClosed;
        _prefsChanged = (_, e) => OnPrefsChanged(e.PropertyName);
        prefs.PropertyChanged += _prefsChanged;
        prefs.RouteChanged += OnRouteChanged;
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

    /// <summary>The three outputs with their screen and NDI source, in the fixed order Audience, Stream, Stage.</summary>
    public IReadOnlyList<OutputRouteViewModel> Routes { get; }

    /// <summary>The audience output.</summary>
    public OutputRouteViewModel Audience => Routes[0];

    /// <summary>The stream output.</summary>
    public OutputRouteViewModel Stream => Routes[1];

    /// <summary>The stage output.</summary>
    public OutputRouteViewModel Stage => Routes[2];

    /// <summary>The state of every output that runs.</summary>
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

    /// <summary>True when no logo image is configured (the Logo button then shows the plain background).</summary>
    public bool NoLogo => string.IsNullOrWhiteSpace(Prefs.LogoImagePath);

    // ------------------------------------------------------------------ what waits for Apply

    // The output settings as they were before the first edit on this page that is not applied yet; null when nothing waits.
    private OutputSettings? _beforeEdits;
    private bool _editing;

    /// <summary>
    /// True while an edit on this page (a screen on or off, its monitor, NDI on or off, a source name) waits for Apply. The preferences
    /// hold the new values at once, as in version 0.1; the engine gets them on Apply (or at the next start).
    /// </summary>
    public bool HasPendingChanges => _beforeEdits is { } before && OutputPart(before) != OutputPart(Prefs.ToOutputSettings());

    /// <summary>True when two outputs that are on use the same monitor: Apply sends nothing until that is solved.</summary>
    public bool HasConflict => Prefs.HasMonitorConflict(Monitors);

    /// <summary>True when the note about edits that wait is shown (a conflict is the more important note).</summary>
    public bool ShowPendingNote => HasPendingChanges && !HasConflict;

    /// <summary>True when the result of the last Apply is shown.</summary>
    public bool ShowApplyStatus => !HasPendingChanges && !HasConflict;

    private void RaisePending()
    {
        OnPropertyChanged(nameof(HasPendingChanges));
        OnPropertyChanged(nameof(HasConflict));
        OnPropertyChanged(nameof(ShowPendingNote));
        OnPropertyChanged(nameof(ShowApplyStatus));
    }

    /// <summary>
    /// The settings to hand to the host when something that applies at once changed (transition, logo): the current
    /// preferences, but with the output part as it was before the edits that still wait for Apply. So a new fade duration
    /// never switches a screen on behind the operator's back.
    /// </summary>
    public OutputSettings SettingsWithoutPendingEdits()
    {
        OutputSettings now = Prefs.ToOutputSettings();
        return _beforeEdits is { } before
            ? before with { DefaultTransition = now.DefaultTransition, TransitionMilliseconds = now.TransitionMilliseconds, LogoImagePath = now.LogoImagePath }
            : now;
    }

    // An edit made on this page: remember what the outputs were before the first one.
    internal void Edit(Action change)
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

        RaisePending();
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
        }
    }

    /// <summary>The engine closed the window: it is off, whatever an edit that still waits here was based on (UI thread; twice does no harm).</summary>
    internal void OnScreenClosed(OutputProfile output)
    {
        if (_beforeEdits is { } before)
        {
            _beforeEdits = before.With(output, before.Of(output) with { ScreenEnabled = false });
            RaisePending();
        }
    }

    private void OnRouteChanged(RoutePreferences route, string property)
    {
        // An output preference that changed outside this page (the engine closed a window, a button of the tool bar) is not
        // an edit that waits here: what "before the edits" means moves along for that one value.
        if (!_editing && _beforeEdits is { } before)
        {
            OutputRouteSettings now = route.ToSettings(), was = before.Of(route.Output);
            _beforeEdits = before.With(route.Output, property switch
            {
                nameof(RoutePreferences.ScreenEnabled) => was with { ScreenEnabled = now.ScreenEnabled },
                nameof(RoutePreferences.MonitorId) => was with { MonitorId = now.MonitorId },
                nameof(RoutePreferences.MonitorRect) => was with { MonitorRect = now.MonitorRect },
                nameof(RoutePreferences.MonitorName) => was with { MonitorName = now.MonitorName },
                nameof(RoutePreferences.MonitorLayout) => was with { MonitorLayout = now.MonitorLayout },
                nameof(RoutePreferences.NdiEnabled) => was with { NdiEnabled = now.NdiEnabled },
                _ => was with { NdiName = now.NdiName },
            });
        }

        Routes.First(r => r.Output == route.Output).OnPrefsChanged(property);
        foreach (OutputRouteViewModel r in Routes)
        {
            r.RaiseMonitorState();
        }

        RaisePending();
    }

    /// <summary>Reads the monitor list of the host again, keeping the chosen monitors (<see cref="MonitorInfo.Chosen"/>).</summary>
    private void ReloadMonitors()
    {
        IReadOnlyList<MonitorInfo> now = _host.GetMonitors();
        // The list is rebuilt with the stored choices kept: a list box that loses its item while the list is empty must not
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

        foreach (OutputRouteViewModel route in Routes)
        {
            route.SelectStoredMonitor();
        }

        RaisePending();
    }

    private bool _reloading;

    /// <summary>True while the monitor list is being rebuilt: what a list box loses then is no choice of the operator.</summary>
    internal bool IsReloading => _reloading;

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

    partial void OnTransitionChanged(Choice<string> value) => Prefs.DefaultTransition = value.Value;

    /// <summary>Applies the output settings to the host.</summary>
    [RelayCommand]
    private Task ApplyAsync()
    {
        if (Prefs.HasMonitorConflict(Monitors))
        {
            // Two windows on one monitor would cover each other. Which one goes is the operator's choice: nothing is sent, and the
            // note next to the button says why.
            return Task.CompletedTask;
        }

        // Everything is read here, at the click and on the UI thread: an edit made while the host is busy is not sent along.
        // A monitor that was chosen and is unplugged for the moment is not "no monitor": the choice stands, the engine
        // opens nothing until exactly that monitor is back, and the operator does not have to switch the screen on again.
        bool away = false, refused = false;
        foreach (OutputRouteViewModel route in Routes.Where(r => r is { ScreenEnabled: true, HasMonitor: false }))
        {
            if (route.ChosenMonitorIsAway)
            {
                away = true;
            }
            else
            {
                // Never guess a monitor: a window that opens on the operator's own screen cannot be closed during a service.
                refused = true;
                Prefs.Of(route.Output).ScreenEnabled = false;
            }
        }

        OutputSettings settings = Prefs.ToOutputSettings();
        OutputSettings? before = _beforeEdits;
        // From this click on nothing waits: a setting that applies at once now sends the same outputs as this Apply, whichever arrives first.
        _beforeEdits = null;
        RaisePending();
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
                    RaisePending();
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
        }
    });

    /// <summary>
    /// Switches the window or the NDI source of one output on or off (a button of the tool bar), after everything that was asked
    /// before. Only that one value goes to the host. When the host refuses, the preference goes back before the next work in
    /// the queue reads the preferences. Call it on the UI thread, with no edits waiting on this page.
    /// </summary>
    public Task SwitchAsync(OutputProfile output, OutputKind kind, bool on)
    {
        RoutePreferences route = Prefs.Of(output);
        bool before = kind == OutputKind.Ndi ? route.NdiEnabled : route.ScreenEnabled;
        Set(on);
        return Enqueue(async () =>
        {
            try
            {
                await Prefs.FlushAsync().ConfigureAwait(false);
                await _host.SwitchAsync(output, kind, on).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                var undone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _ui.Post(() =>
                {
                    try
                    {
                        Set(before);
                    }
                    finally
                    {
                        undone.SetResult();
                    }
                });
                await undone.Task.ConfigureAwait(false);
                _onError(ex);
            }
        });

        void Set(bool value)
        {
            if (kind == OutputKind.Ndi)
            {
                route.NdiEnabled = value;
            }
            else
            {
                route.ScreenEnabled = value;
            }
        }
    }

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
        _host.ScreenClosed -= _screenClosed;
        Prefs.RouteChanged -= OnRouteChanged;
        Prefs.PropertyChanged -= _prefsChanged;
    }
}
