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
        foreach (MonitorInfo m in host.GetMonitors())
        {
            Monitors.Add(m);
        }

        _selectedMonitor = Monitors.FirstOrDefault(m => m.Id == prefs.AudienceMonitorId) ?? Monitors.FirstOrDefault(m => m.IsPrimary);
        Refresh();
    }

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

    /// <summary>True when there are no outputs to list.</summary>
    public bool IsEmpty => Rows.Count == 0;

    /// <summary>Reads the host again (UI thread).</summary>
    public void Refresh()
    {
        Rows.Clear();
        foreach (OutputInfo o in _host.Outputs)
        {
            Rows.Add(new OutputRowViewModel(o));
        }

        NdiMissing = !_host.Ndi.RuntimeAvailable;
        NdiMessage = _host.Ndi.Message ?? Loc.Get("Outputs.NdiMissingGuidance");
        OnPropertyChanged(nameof(IsEmpty));
    }

    partial void OnSelectedMonitorChanged(MonitorInfo? value) => Prefs.AudienceMonitorId = value?.Id ?? string.Empty;

    partial void OnTransitionChanged(Choice<string> value) => Prefs.DefaultTransition = value.Value;

    /// <summary>Applies the output settings to the host.</summary>
    [RelayCommand]
    private async Task ApplyAsync()
    {
        try
        {
            await Prefs.FlushAsync().ConfigureAwait(false);
            await _host.ApplyAsync(Prefs.ToOutputSettings()).ConfigureAwait(false);
            _ui.Post(() => ApplyStatus = Loc.Get("Outputs.Applied"));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            _onError(ex);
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
    public void Dispose() => _host.Changed -= _changed;
}
