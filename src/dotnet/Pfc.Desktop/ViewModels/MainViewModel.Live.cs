// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Domain;
using Pfc.Show;

namespace Pfc.Desktop.ViewModels;

/// <summary>The Live part of the main window: output buttons, paging, the prompt and the pairing banner (work package UX4).</summary>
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

    [ObservableProperty]
    private PromptViewModel? _prompt;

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

    partial void OnLiveCreated() => Host.Outputs.AudienceScreenClosed += OnAudienceScreenClosed;

    partial void DisposeLive() => Host.Outputs.AudienceScreenClosed -= OnAudienceScreenClosed;

    partial void RenderLive(ShowState s)
    {
        IsBlank = s.Blank;
        IsLogo = s.Logo;
        IsTextClear = s.Live is null;
        IsAllClear = s.Live is null && !s.Logo && s.LowerThird is null && s.Announcement is null && s.Message is null;
        Live.Update(s);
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

    private void OpenPrompt(PromptKind kind) => Prompt = new PromptViewModel(kind, Show, () => Prompt = null);
}
