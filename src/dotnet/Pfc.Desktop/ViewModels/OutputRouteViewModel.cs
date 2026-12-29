// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Engine.Client;

namespace Pfc.Desktop.ViewModels;

/// <summary>
/// One output (Audience, Stream or Stage) on the Outputs page: its screen and its NDI source. Everything here waits for
/// Apply; the page (<see cref="OutputsViewModel"/>) keeps track of that.
/// </summary>
public sealed partial class OutputRouteViewModel : ObservableObject
{
    private readonly OutputsViewModel _page;
    private readonly RoutePreferences _prefs;
    private bool _loading;

    [ObservableProperty]
    private MonitorInfo? _selectedMonitor;

    internal OutputRouteViewModel(OutputsViewModel page, RoutePreferences prefs)
    {
        _page = page;
        _prefs = prefs;
    }

    /// <summary>Which output this is.</summary>
    public OutputProfile Output => _prefs.Output;

    /// <summary>The name of the output.</summary>
    public string Name => Loc.Get("Output." + Output);

    /// <summary>The heading above its rows.</summary>
    public string Heading => Loc.Get("Settings.Group." + Output);

    /// <summary>What the output shows, and to whom.</summary>
    public string Help => Loc.Get("Settings.Output." + Output + "Help");

    /// <summary>The monitors to choose from.</summary>
    public ObservableCollection<MonitorInfo> Monitors => _page.Monitors;

    /// <summary>Name of the monitor list for a screen reader.</summary>
    public string MonitorLabel => Name + ": " + Loc.Get("Outputs.Monitor");

    /// <summary>Name of the screen switch for a screen reader.</summary>
    public string ScreenLabel => Name + ": " + Loc.Get("Outputs.OnScreen");

    /// <summary>Name of the NDI switch for a screen reader.</summary>
    public string NdiLabel => Name + ": " + Loc.Get("Outputs.OverNdi");

    /// <summary>Name of the field with the NDI name for a screen reader.</summary>
    public string NdiNameLabel => Name + ": " + Loc.Get("Outputs.NdiName");

    /// <summary>Whether the window is on (waits for Apply).</summary>
    public bool ScreenEnabled
    {
        get => _prefs.ScreenEnabled;
        set => _page.Edit(() => _prefs.ScreenEnabled = value);
    }

    /// <summary>Whether the output is sent over NDI (waits for Apply).</summary>
    public bool NdiEnabled
    {
        get => _prefs.NdiEnabled;
        set => _page.Edit(() => _prefs.NdiEnabled = value);
    }

    /// <summary>The NDI source name (waits for Apply).</summary>
    public string NdiName
    {
        get => _prefs.NdiName;
        set => _page.Edit(() => _prefs.NdiName = value ?? string.Empty);
    }

    /// <summary>True when the operator chose a monitor that is connected; the window cannot be switched on before.</summary>
    public bool HasMonitor => SelectedMonitor is not null;

    /// <summary>The switch works with a chosen monitor, and always for switching off (a window that waits for a monitor that is away).</summary>
    public bool CanSwitchScreen => HasMonitor || _prefs.ScreenEnabled;

    /// <summary>
    /// The monitor suggested for the audience while none is chosen: the first one that is not the primary (the operator's own
    /// screen) and that no other output uses. It is only a suggestion; nothing opens before the operator accepts it or picks
    /// another monitor. The other outputs get no suggestion: most churches send those over NDI.
    /// </summary>
    public MonitorInfo? SuggestedMonitor => Output == OutputProfile.Audience && SelectedMonitor is null
        ? Monitors.FirstOrDefault(m => !m.IsPrimary && !_page.Prefs.Routes.Any(r => r != _prefs && r.MonitorPlace(Monitors) == m.Rect))
        : null;

    /// <summary>True while a suggestion is on offer.</summary>
    public bool HasSuggestion => SuggestedMonitor is not null;

    /// <summary>Text of the suggestion.</summary>
    public string SuggestionText => SuggestedMonitor is { } m ? Loc.Format("Outputs.MonitorSuggestion", m.Name, m.Width, m.Height) : string.Empty;

    /// <summary>
    /// True when a monitor was chosen earlier and is not connected now. The choice is kept: the window stays asked for and
    /// opens by itself, on that monitor only, when it is back.
    /// </summary>
    public bool ChosenMonitorIsAway => SelectedMonitor is null
        && Pfc.App.AppSettings.ParseMonitor(_prefs.MonitorId, _prefs.MonitorRect, _prefs.MonitorLayout).Rect is not null;

    /// <summary>What the page says while the chosen monitor is away; the promise that the window opens by itself only when it is switched on.</summary>
    public string MonitorAwayText => _prefs.ScreenEnabled
        ? Loc.Get("Outputs.MonitorAway") + " " + Loc.Get("Outputs.MonitorAwayOpens")
        : Loc.Get("Outputs.MonitorAway");

    /// <summary>
    /// True when the chosen monitor is connected but was stored without what recognises it reliably (its name and the set
    /// of monitors): a choice from an earlier version, or one made before the engine reported its monitors. Nothing is
    /// filled in silently, because the monitor at the stored place may not be the one that was meant; the operator
    /// confirms it once (<see cref="ConfirmMonitorCommand"/>).
    /// </summary>
    public bool NeedsConfirmation => SelectedMonitor is { } m
        && (string.IsNullOrWhiteSpace(_prefs.MonitorLayout) || (string.IsNullOrEmpty(_prefs.MonitorName) && m.SystemName.Length > 0));

    /// <summary>The switched-on output that uses the same monitor, or null. A monitor shows one output.</summary>
    public OutputProfile? MonitorInUseBy => _page.Prefs.MonitorInUseBy(Output, Monitors);

    /// <summary>True when another output that is on uses the same monitor.</summary>
    public bool HasConflict => MonitorInUseBy is not null;

    /// <summary>What to do about the monitor that another output uses, or empty.</summary>
    public string ConflictText => MonitorInUseBy is { } other ? Loc.Format("Outputs.MonitorInUse", Loc.Get("Output." + other)) : string.Empty;

    /// <summary>Accepts the suggested monitor.</summary>
    [RelayCommand]
    private void UseSuggestedMonitor()
    {
        if (SuggestedMonitor is { } m)
        {
            SelectedMonitor = m;
        }
    }

    /// <summary>Stores the name of the selected monitor and the set of monitors that is connected now.</summary>
    [RelayCommand]
    private void ConfirmMonitor()
    {
        if (SelectedMonitor is { } m)
        {
            _page.Edit(() => StoreChoice(m));
            RaiseMonitorState();
        }
    }

    /// <summary>
    /// Selects the stored choice in a monitor list that was read again. No fallback to the primary monitor, and none to the
    /// stored number when the stored rectangle is gone: an unplugged monitor leaves nothing selected (the stored choice stays,
    /// so the monitor is chosen again when it is back).
    /// </summary>
    internal void SelectStoredMonitor()
    {
        _loading = true;
        try
        {
            SelectedMonitor = _prefs.ChosenMonitor(Monitors);
        }
        finally
        {
            _loading = false;
        }

        RaiseMonitorState();
    }

    /// <summary>A preference of this output changed, here or elsewhere.</summary>
    internal void OnPrefsChanged(string property)
    {
        switch (property)
        {
            case nameof(RoutePreferences.ScreenEnabled):
                OnPropertyChanged(nameof(ScreenEnabled));
                break;
            case nameof(RoutePreferences.NdiEnabled):
                OnPropertyChanged(nameof(NdiEnabled));
                break;
            case nameof(RoutePreferences.NdiName):
                OnPropertyChanged(nameof(NdiName));
                break;
        }
    }

    /// <summary>Everything the page says about the monitor; also after a change of another output, which may use the same one.</summary>
    internal void RaiseMonitorState()
    {
        OnPropertyChanged(nameof(HasMonitor));
        OnPropertyChanged(nameof(ChosenMonitorIsAway));
        OnPropertyChanged(nameof(MonitorAwayText));
        OnPropertyChanged(nameof(CanSwitchScreen));
        OnPropertyChanged(nameof(NeedsConfirmation));
        OnPropertyChanged(nameof(SuggestedMonitor));
        OnPropertyChanged(nameof(HasSuggestion));
        OnPropertyChanged(nameof(SuggestionText));
        OnPropertyChanged(nameof(MonitorInUseBy));
        OnPropertyChanged(nameof(HasConflict));
        OnPropertyChanged(nameof(ConflictText));
    }

    private void StoreChoice(MonitorInfo? value)
    {
        _prefs.MonitorId = value?.Id ?? string.Empty;
        _prefs.MonitorRect = value?.Rect ?? string.Empty;
        _prefs.MonitorName = value?.SystemName ?? string.Empty;
        _prefs.MonitorLayout = value is null ? string.Empty : MonitorInfo.LayoutOf(Monitors);
    }

    partial void OnSelectedMonitorChanged(MonitorInfo? value)
    {
        if (!_loading && !_page.IsReloading)
        {
            _page.Edit(() =>
            {
                StoreChoice(value);
                if (value is null)
                {
                    _prefs.ScreenEnabled = false;
                }
            });
        }

        RaiseMonitorState();
    }
}
