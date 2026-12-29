// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Engine.Client;

namespace Pfc.Desktop.ViewModels;

/// <summary>What the window of an output really does, as the engine reports it (not what the operator asked for).</summary>
public enum OutputScreenState
{
    /// <summary>No monitor was chosen, or the chosen monitor is not connected: the window cannot be switched on.</summary>
    NoScreen,

    /// <summary>Switched off.</summary>
    Off,

    /// <summary>Asked for, but the engine has not confirmed it yet.</summary>
    Starting,

    /// <summary>The engine shows the window.</summary>
    On,

    /// <summary>The engine reports a problem with the window.</summary>
    Problem,
}

/// <summary>
/// One output (Audience, Stream or Stage) as the tool bar and the Outputs menu show it: what its window and its NDI source do
/// now, and the two switches. Each output can go to a screen, over NDI, or both.
/// </summary>
public sealed partial class OutputToolViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly RoutePreferences _prefs;
    private readonly Services.IUiDispatcher _ui;

    internal OutputToolViewModel(MainViewModel main, OutputProfile output, Services.IUiDispatcher ui)
    {
        _main = main;
        _prefs = main.Prefs.Of(output);
        _ui = ui;
    }

    /// <summary>Which output this is.</summary>
    public OutputProfile Output => _prefs.Output;

    /// <summary>The name of the output.</summary>
    public string Name => Loc.Get("Output." + Output);

    private IOutputHost Host => _main.Host.Outputs;

    private OutputInfo? Find(OutputKind kind) => Host.Outputs.FirstOrDefault(o => o.Kind == kind && o.Profile == Output.ToString());

    /// <summary>What was last asked of the engine: the preferences, without an edit on the Outputs page that still waits for Apply.</summary>
    private OutputRouteSettings Asked => (_main.Settings.OutputsIfMade?.SettingsWithoutPendingEdits() ?? _main.Prefs.ToOutputSettings()).Of(Output);

    private MonitorInfo? ChosenMonitor => _prefs.ChosenMonitor(Host.GetMonitors());

    private OutputProfile? InUseBy => _main.Prefs.MonitorInUseBy(Output, Host.GetMonitors());

    // ------------------------------------------------------------------ the screen

    /// <summary>
    /// What the window does now. "On" is what the engine confirmed, not what was asked for: an engine that is still
    /// starting reports a warning, and that is "starting". A window the engine still shows is never called off.
    /// </summary>
    public OutputScreenState ScreenState => (Find(OutputKind.Display)?.State, Asked.ScreenEnabled) switch
    {
        (OutputState.Ok, _) => OutputScreenState.On,
        (OutputState.Error, _) => OutputScreenState.Problem,
        (_, true) => OutputScreenState.Starting,
        _ => ChosenMonitor is null ? OutputScreenState.NoScreen : OutputScreenState.Off,
    };

    /// <summary>True when the engine confirmed that the window is on.</summary>
    public bool IsScreenOn => ScreenState == OutputScreenState.On;

    /// <summary>The colour of the dot of the screen.</summary>
    public StatusLevel ScreenLevel => ScreenState switch
    {
        OutputScreenState.On => StatusLevel.Green,
        OutputScreenState.Starting => StatusLevel.Orange,
        OutputScreenState.Problem => StatusLevel.Red,
        _ => StatusLevel.Grey,
    };

    /// <summary>The state of the window in words.</summary>
    public string ScreenText => ScreenState switch
    {
        OutputScreenState.On => ChosenMonitor is { } m ? Loc.Format("Shell.Output.OnAt", m.Name) : Loc.Get("Shell.Output.On"),
        OutputScreenState.Starting => Message(OutputKind.Display) ?? Loc.Get("Shell.Output.Starting"),
        OutputScreenState.Problem => InUseText ?? Message(OutputKind.Display) ?? Loc.Get("Shell.Output.Problem"),
        OutputScreenState.Off => Loc.Get("Shell.Output.Off"),
        _ => Loc.Get("Shell.Output.NoScreen"),
    };

    /// <summary>What the screen button does: switch on, switch off, or choose a screen first.</summary>
    public string ScreenActionText => ScreenState switch
    {
        OutputScreenState.NoScreen => Loc.Get("Shell.Output.Choose"),
        OutputScreenState.Off => Loc.Get("Shell.Output.TurnOn"),
        _ => Loc.Get("Shell.Output.TurnOff"),
    };

    /// <summary>The screen button for a screen reader.</summary>
    public string ScreenActionName => $"{Name}, {Loc.Get("Outputs.KindDisplay")}: {ScreenActionText}";

    /// <summary>Tooltip of the menu item when a click cannot switch the window on, or null.</summary>
    public string? ScreenHint => ScreenState switch
    {
        OutputScreenState.NoScreen => Loc.Get("Shell.Output.NoScreen"),
        OutputScreenState.Off => InUseText,
        _ => null,
    };

    private string? InUseText => InUseBy is { } other ? Loc.Format("Outputs.MonitorInUse", Loc.Get("Output." + other)) : null;

    // ------------------------------------------------------------------ NDI

    /// <summary>True when the output is sent over NDI (asked for, or still running).</summary>
    public bool IsNdiOn => Asked.NdiEnabled || Find(OutputKind.Ndi) is not null;

    /// <summary>The colour of the dot of the NDI source; grey also while nobody receives it.</summary>
    public StatusLevel NdiLevel => Find(OutputKind.Ndi)?.State switch
    {
        OutputState.Ok => StatusLevel.Green,
        OutputState.Warning => StatusLevel.Orange,
        OutputState.Error => StatusLevel.Red,
        null when Asked.NdiEnabled => StatusLevel.Orange,
        _ => StatusLevel.Grey,
    };

    /// <summary>The state of the NDI source in words: its name, and what is the matter with it.</summary>
    public string NdiText => Find(OutputKind.Ndi) is { } ndi
        ? Loc.Format("Shell.Output.OnAt", ndi.Name) + (Message(OutputKind.Ndi) is { } message ? " · " + message : string.Empty)
        : Loc.Get(Asked.NdiEnabled ? "Shell.Output.Starting" : "Shell.Output.Off");

    /// <summary>What the NDI button does.</summary>
    public string NdiActionText => Loc.Get(IsNdiOn ? "Shell.Output.TurnOff" : "Shell.Output.TurnOn");

    /// <summary>The NDI button for a screen reader.</summary>
    public string NdiActionName => $"{Name}, NDI: {NdiActionText}";

    // ------------------------------------------------------------------ together

    /// <summary>The colour of the dot on the tool bar button: a problem on either way out shows; green when one of them works.</summary>
    public StatusLevel Level
    {
        get
        {
            StatusLevel[] both = [ScreenLevel, NdiLevel];
            return both.Contains(StatusLevel.Red) ? StatusLevel.Red
                : both.Contains(StatusLevel.Orange) ? StatusLevel.Orange
                : both.Contains(StatusLevel.Green) ? StatusLevel.Green
                : StatusLevel.Grey;
        }
    }

    /// <summary>Tooltip of the tool bar button: both ways out.</summary>
    public string Summary => $"{Loc.Get("Outputs.KindDisplay")}: {ScreenText}\nNDI: {NdiText}";

    private string? Message(OutputKind kind) => Find(kind)?.Message is { Length: > 0 } message ? message : null;

    /// <summary>Everything may have changed: the host reported something, or a preference changed.</summary>
    internal void Raise() => OnPropertyChanged(string.Empty);

    /// <summary>
    /// Switches the window on or off. Without a chosen, connected monitor, or with one that another output uses, it switches
    /// nothing on and opens the Outputs page instead: a window never opens on a monitor the operator did not choose, nor over
    /// another output.
    /// </summary>
    [RelayCommand]
    private Task ToggleScreenAsync()
    {
        bool turnOn = ScreenState is OutputScreenState.Off or OutputScreenState.NoScreen;
        return SwitchAsync(!turnOn || (ChosenMonitor is not null && InUseBy is null), () => _prefs.ScreenEnabled, v => _prefs.ScreenEnabled = v, turnOn);
    }

    /// <summary>Switches the NDI source on or off; the other sources keep running.</summary>
    [RelayCommand]
    private Task ToggleNdiAsync() => SwitchAsync(true, () => _prefs.NdiEnabled, v => _prefs.NdiEnabled = v, !IsNdiOn);

    // While edits on the Outputs page wait for Apply the page opens instead, so that nothing half-typed is sent along. The
    // page hands the change to the engine, in its own queue.
    private async Task SwitchAsync(bool possible, Func<bool> read, Action<bool> write, bool on)
    {
        OutputsViewModel page = _main.Settings.Outputs;
        if (page.HasPendingChanges || !possible)
        {
            await _main.OpenSettings(SettingsPage.Outputs).ConfigureAwait(false);
            return;
        }

        bool before = read();
        var failed = false;
        void OnHostFailed() => failed = true;
        write(on);
        page.ApplyFailed += OnHostFailed;
        try
        {
            await page.ApplyAtOnceAsync().ConfigureAwait(false);
        }
        finally
        {
            page.ApplyFailed -= OnHostFailed;
        }

        _ui.Post(() =>
        {
            if (failed)
            {
                // Not done: the preference says again what the engine was last told.
                write(before);
            }

            Raise();
        });
    }
}
