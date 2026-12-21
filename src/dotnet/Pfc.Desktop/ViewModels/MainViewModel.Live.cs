// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Domain;
using Pfc.Show;

namespace Pfc.Desktop.ViewModels;

/// <summary>
/// The Live part of the main window: output buttons, the layer rail, paging, the quick inputs and the pairing banner
/// (work package UX4).
/// </summary>
public sealed partial class MainViewModel
{
    [ObservableProperty]
    private bool _isBlank;

    [ObservableProperty]
    private bool _isLogo;

    [ObservableProperty]
    private bool _isTextClear;

    [ObservableProperty]
    private bool _isAllClear;

    /// <summary>
    /// The quick input that has the cursor, or null. While it is set, <c>Escape</c> gives the keys back to the slides; the
    /// inputs themselves stay where they are, in the tabs of the Live column.
    /// </summary>
    [ObservableProperty]
    private PromptViewModel? _prompt;

    /// <summary>The quick input whose tab is open.</summary>
    [ObservableProperty]
    private PromptViewModel? _selectedInput;

    /// <summary>True when the strip of a narrow window shows its row with the quick inputs.</summary>
    [ObservableProperty]
    private bool _stripInputsOpen;

    [ObservableProperty]
    private SlideTileViewModel? _previewTile;

    [ObservableProperty]
    private string? _pairingPrompt;

    /// <summary>The short check code of the pending pairing; the operator compares it with the phone.</summary>
    [ObservableProperty]
    private string? _pairingCheckCode;

    /// <summary>Address, request count and the instruction for the pending pairing.</summary>
    [ObservableProperty]
    private string? _pairingDetail;

    /// <summary>True when more than one device asked to pair with the same code (an attempt to intercept).</summary>
    [ObservableProperty]
    private bool _pairingWarn;

    /// <summary>The tabs below the live picture, in their fixed order. There are no others (timers, sound and macros do not exist).</summary>
    public IReadOnlyList<PromptViewModel> Inputs { get; private set; } = [];

    /// <summary>The rail beside the live picture: one button per layer that can be cleared.</summary>
    public IReadOnlyList<LayerButtonViewModel> Layers { get; private set; } = [];

    /// <summary>Raised when a shortcut opened a quick input: the view that is on screen puts the cursor in its field.</summary>
    public event Action? InputFocusRequested;

    partial void OnLiveCreated()
    {
        Host.Outputs.AudienceScreenClosed += OnAudienceScreenClosed;
        Inputs = new[] { PromptKind.StageMessage, PromptKind.LowerThird, PromptKind.Announcement, PromptKind.Message }
            .Select(kind => new PromptViewModel(kind, Show, () => Prompt = null))
            .ToList();
        Layers = Enum.GetValues<ClearLayer>()
            .Select(layer => new LayerButtonViewModel(layer, new RelayCommand(() => Execute(new OutputClear(layer)))))
            .ToList();
        SelectedInput = Inputs[0];
    }

    partial void OnSelectedInputChanged(PromptViewModel? value)
    {
        foreach (PromptViewModel input in Inputs)
        {
            input.IsSelected = ReferenceEquals(input, value);
        }
    }

    /// <summary>Opens the tab of a quick input.</summary>
    [RelayCommand]
    private void SelectInput(PromptViewModel? input)
    {
        if (input is not null && Inputs.Contains(input))
        {
            // The cursor goes to the field: after a click on a tab the operator types, and typing must never page the slides.
            SelectedInput = input;
            RequestInputFocus();
        }
    }

    /// <summary>Shows or hides the row with the quick inputs in the strip of a narrow window.</summary>
    [RelayCommand]
    private void ToggleStripInputs() => StripInputsOpen = !StripInputsOpen;

    partial void DisposeLive() => Host.Outputs.AudienceScreenClosed -= OnAudienceScreenClosed;

    partial void RenderLive(ShowState s)
    {
        IsBlank = s.Blank;
        IsLogo = s.Logo;
        IsTextClear = s.Live is null;
        IsAllClear = s.Live is null && !s.Logo && s.LowerThird is null && s.Announcement is null && s.Message is null;
        Live.Update(s);
        foreach (LayerButtonViewModel layer in Layers)
        {
            layer.IsOn = LayerButtonViewModel.IsOnScreen(layer.Layer, s);
        }

        foreach (PromptViewModel input in Inputs)
        {
            input.Update(s);
        }

        PreviewTile = s.Preview is { } p
            ? new SlideTileViewModel(p.ItemId, p.Index, p.Slide, Themes.Get(p.ThemeId), static _ => { })
            : null;
    }

    /// <summary>The operator closed the audience window (Esc / Alt+F4 on the primary monitor): the switch goes off in the UI as well.</summary>
    private void OnAudienceScreenClosed() => _ui.Post(() => Prefs.AudienceScreenEnabled = false);

    private void RenderPairing()
    {
        PairingRequestInfo? pending = Host.Remote.PendingPairing;
        PairingPrompt = pending is null ? null : Loc.Format("Pairing.Prompt", pending.DeviceName, pending.Platform, Loc.Get("Role." + RoleOf(pending.Role)));
        PairingCheckCode = pending is null || pending.CheckCode.Length == 0 ? null : pending.CheckCode;
        PairingWarn = pending is { RequestsForCode: > 1 };
        PairingDetail = pending is null
            ? null
            : Loc.Format("Pairing.Detail", pending.RemoteAddress.Length == 0 ? Loc.Get("Pairing.UnknownAddress") : pending.RemoteAddress)
              + (PairingWarn ? " " + Loc.Format("Pairing.MultipleRequests", pending.RequestsForCode) : string.Empty)
              + " " + Loc.Get("Pairing.CheckInstruction");
    }

    private static string RoleOf(string role) => role switch
    {
        "operator" => nameof(RemoteRole.Operator),
        "stage-viewer" => nameof(RemoteRole.StageViewer),
        _ => nameof(RemoteRole.Remote),
    };

    /// <summary>Lets the device that waits for confirmation pair.</summary>
    [RelayCommand]
    private void AllowPairing() => Host.Remote.RespondToPairing(true);

    /// <summary>Refuses the device that waits for confirmation.</summary>
    [RelayCommand]
    private void DenyPairing() => Host.Remote.RespondToPairing(false);

    /// <summary>Toggles Blank (F1).</summary>
    [RelayCommand]
    private void Blank() => Execute(new OutputBlank(!Show.State.Blank));

    /// <summary>Toggles Logo (F2).</summary>
    [RelayCommand]
    private void Logo() => Execute(new OutputLogo(!Show.State.Logo));

    /// <summary>Clears the text layer (F3).</summary>
    [RelayCommand]
    private void ClearText() => Execute(new OutputClear(ClearLayer.Slide));

    /// <summary>Clears everything (F4).</summary>
    [RelayCommand]
    private void ClearAll() => Execute(new OutputClear(ClearLayer.All));

    /// <summary>Next slide.</summary>
    [RelayCommand]
    private void Next() => Execute(new SlideNext());

    /// <summary>Previous slide.</summary>
    [RelayCommand]
    private void Previous() => Execute(new SlidePrev());

    /// <summary>Puts the preview slide live (preview mode).</summary>
    [RelayCommand]
    private void Take() => Execute(new Take());

    private void SelectItemOffset(int delta)
    {
        ShowState s = Show.State;
        IReadOnlyList<OutlineItem>? items = s.Service?.Items;
        if (items is null || items.Count == 0)
        {
            return;
        }

        int current = items.ToList().FindIndex(i => i.ItemId == s.SelectedItemId);
        int target = Math.Clamp(current < 0 ? 0 : current + delta, 0, items.Count - 1);
        if (target != current)
        {
            Execute(new ItemSelect(items[target].ItemId));
        }
    }

    /// <summary>Ctrl+L and Ctrl+M: opens the tab of the input and puts the cursor in its field (in the strip when the window is narrow).</summary>
    private void OpenPrompt(PromptKind kind)
    {
        PromptViewModel input = Inputs.First(i => i.Kind == kind);
        input.Update(Show.State);
        input.TakeFromScreen();
        SelectedInput = input;
        RequestInputFocus();
    }

    /// <summary>
    /// Asks the view that is on screen to put the cursor in the field of the open tab. A hidden Live column comes back for it:
    /// without a field the typing would go to the live shortcuts.
    /// </summary>
    public void RequestInputFocus()
    {
        if (IsNarrow)
        {
            StripInputsOpen = true;
        }
        else if (!Prefs.LiveColumnVisible)
        {
            Prefs.LiveColumnVisible = true;
        }

        Prompt = SelectedInput;
        InputFocusRequested?.Invoke();
    }
}
