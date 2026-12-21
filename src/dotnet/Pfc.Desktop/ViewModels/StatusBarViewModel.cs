// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;

namespace Pfc.Desktop.ViewModels;

/// <summary>Colour class of a status dot.</summary>
public enum StatusLevel
{
    /// <summary>Off or not configured.</summary>
    Grey,

    /// <summary>Fine.</summary>
    Green,

    /// <summary>Starting or degraded.</summary>
    Orange,

    /// <summary>Failed.</summary>
    Red,
}

/// <summary>One dot with a short text in the status bar.</summary>
public sealed partial class StatusItemViewModel : ObservableObject
{
    [ObservableProperty]
    private StatusLevel _level;

    [ObservableProperty]
    private string _text = string.Empty;

    /// <summary>Creates an item.</summary>
    public StatusItemViewModel(string name) => Name = name;

    /// <summary>Name, e.g. "Audience".</summary>
    public string Name { get; }

    /// <summary>Name plus detail text.</summary>
    public string Display => Text.Length == 0 ? Name : Name + " · " + Text;

    partial void OnTextChanged(string value) => OnPropertyChanged(nameof(Display));
}

/// <summary>The status bar: output state, NDI, remotes and the CCLI indicator.</summary>
public sealed partial class StatusBarViewModel : ObservableObject
{
    private readonly IOutputStatusSource _outputs;
    private readonly IRemoteHost _remote;
    private readonly UiPreferences _prefs;
    private readonly Action? _restartEngine;

    [ObservableProperty]
    private bool _hasOutputProblem;

    [ObservableProperty]
    private string _ndiText = string.Empty;

    [ObservableProperty]
    private StatusLevel _ndiLevel;

    [ObservableProperty]
    private string _remoteText = string.Empty;

    [ObservableProperty]
    private StatusLevel _remoteLevel;

    [ObservableProperty]
    private StatusLevel _ccliLevel;

    [ObservableProperty]
    private string _ccliText = string.Empty;

    /// <summary>Creates the status bar.</summary>
    public StatusBarViewModel(IOutputStatusSource outputs, IRemoteHost remote, UiPreferences prefs, Action? restartEngine = null)
    {
        _restartEngine = restartEngine;
        _outputs = outputs;
        _remote = remote;
        _prefs = prefs;
        Outputs = [new StatusItemViewModel(Loc.Get("Output.Audience")), new StatusItemViewModel(Loc.Get("Output.Stream")), new StatusItemViewModel(Loc.Get("Output.Stage"))];
        _prefs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UiPreferences.CcliLicenceNumber))
            {
                Refresh();
            }
        };
        Refresh();
    }

    /// <summary>The Audience, Stream and Stage dots.</summary>
    public ObservableCollection<StatusItemViewModel> Outputs { get; }

    /// <summary>Starts a new engine at once (shown next to a red output).</summary>
    [RelayCommand]
    private void RestartEngine() => _restartEngine?.Invoke();

    /// <summary>Reads the sources again (UI thread).</summary>
    public void Refresh()
    {
        HasOutputProblem = _restartEngine is not null && _outputs.Outputs.Any(o => o.State == OutputState.Error);
        string[] profiles = ["Audience", "Stream", "Stage"];
        for (int i = 0; i < profiles.Length; i++)
        {
            OutputInfo[] mine = _outputs.Outputs.Where(o => o.Profile == profiles[i]).ToArray();
            StatusItemViewModel item = Outputs[i];
            if (mine.Length == 0)
            {
                item.Level = StatusLevel.Grey;
                item.Text = string.Empty;
                continue;
            }

            OutputInfo worst = mine.OrderByDescending(o => o.State).First();
            item.Level = Level(worst.State);
            item.Text = worst.State is OutputState.Warning or OutputState.Error && worst.Message is { Length: > 0 } m ? m : string.Empty;
        }

        NdiSummary ndi = _outputs.Ndi;
        if (!ndi.RuntimeAvailable)
        {
            NdiLevel = StatusLevel.Orange;
            NdiText = Loc.Get("Status.NdiMissing");
        }
        else
        {
            NdiLevel = ndi.SourceCount > 0 ? StatusLevel.Green : StatusLevel.Grey;
            NdiText = Loc.Format("Status.Ndi", ndi.SourceCount, ndi.ReceiverCount);
        }

        int clients = _remote.ConnectedClients.Count;
        RemoteText = Loc.Format("Status.Remote", clients);
        RemoteLevel = clients > 0 ? StatusLevel.Green : StatusLevel.Grey;

        bool ccli = !string.IsNullOrWhiteSpace(_prefs.CcliLicenceNumber);
        CcliLevel = ccli ? StatusLevel.Green : StatusLevel.Orange;
        CcliText = Loc.Get(ccli ? "Status.Ccli" : "Status.CcliMissing");
    }

    private static StatusLevel Level(OutputState s) => s switch
    {
        OutputState.Ok => StatusLevel.Green,
        OutputState.Warning => StatusLevel.Orange,
        OutputState.Error => StatusLevel.Red,
        _ => StatusLevel.Grey,
    };
}
