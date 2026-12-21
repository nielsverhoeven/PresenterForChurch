// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;
using Pfc.Show;

namespace Pfc.Desktop.ViewModels;

/// <summary>The quick inputs of the Live column. There is one tab per kind, and no other tabs.</summary>
public enum PromptKind
{
    /// <summary>Name and role (a lower third on the audience and stream outputs): Ctrl+L.</summary>
    LowerThird,

    /// <summary>Stage message: Ctrl+M.</summary>
    StageMessage,

    /// <summary>A notice (the announcement layer).</summary>
    Announcement,

    /// <summary>A short message over everything.</summary>
    Message,
}

/// <summary>
/// One quick input of the Live column: a text (and for name and role a second line) with Show and Clear, and whether its layer is
/// on screen now. It lives as long as the window, so what was typed stays for the next time. It is not a dialog: the rest of the
/// window keeps working.
/// </summary>
public sealed partial class PromptViewModel : ObservableObject
{
    private readonly ShowController _show;
    private readonly Action _close;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    private string _text = string.Empty;

    [ObservableProperty]
    private string _subtitle = string.Empty;

    /// <summary>True while this input's layer is on screen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    [NotifyCanExecuteChangedFor(nameof(ClearOutputCommand))]
    private bool _isOn;

    /// <summary>What is on screen in this layer now (empty when nothing is).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    private string _onScreen = string.Empty;

    /// <summary>True while this is the tab that is open.</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Creates the input. <paramref name="close"/> is called after Show and Clear, so that the keys go back to the slides.</summary>
    public PromptViewModel(PromptKind kind, ShowController show, Action close)
    {
        Kind = kind;
        _show = show;
        _close = close;
        Update(show.State);
        TakeFromScreen();
    }

    /// <summary>The kind of input.</summary>
    public PromptKind Kind { get; }

    /// <summary>True for name and role (it has a second line).</summary>
    public bool HasSubtitle => Kind == PromptKind.LowerThird;

    /// <summary>Name of the tab.</summary>
    public string Title => Loc.Get(Kind switch
    {
        PromptKind.LowerThird => "Live.Tab.NameRole",
        PromptKind.StageMessage => "Live.Tab.StageMessage",
        PromptKind.Announcement => "Live.Tab.Notice",
        _ => "Live.Tab.Message",
    });

    /// <summary>Label of the first box.</summary>
    public string TextLabel => Loc.Get(Kind switch
    {
        PromptKind.LowerThird => "Prompt.Name",
        PromptKind.StageMessage => "Prompt.Message",
        PromptKind.Announcement => "Live.Input.Notice",
        _ => "Live.Input.Message",
    });

    /// <summary>One line that says whether the layer is on screen, and with what.</summary>
    public string StateText => IsOn ? Loc.Format("Live.Input.OnScreen", OnScreen) : Loc.Get("Live.Input.Off");

    /// <summary>Follows the show state (UI thread).</summary>
    public void Update(ShowState state)
    {
        string? now = Kind switch
        {
            PromptKind.LowerThird => state.LowerThird is { } l ? (string.IsNullOrEmpty(l.Subtitle) ? l.Title : l.Title + " · " + l.Subtitle) : null,
            PromptKind.StageMessage => string.IsNullOrEmpty(state.StageMessage) ? null : state.StageMessage,
            PromptKind.Announcement => state.Announcement is { } a ? a.Text ?? string.Empty : null,
            _ => state.Message,
        };
        OnScreen = now ?? string.Empty;
        IsOn = now is not null;
    }

    /// <summary>An empty input takes over what is on screen (somebody else may have put it there), so that it can be changed.</summary>
    public void TakeFromScreen()
    {
        if (!IsOn || Text.Length > 0 || Subtitle.Length > 0)
        {
            return;
        }

        ShowState state = _show.State;
        if (Kind == PromptKind.LowerThird)
        {
            Text = state.LowerThird?.Title ?? string.Empty;
            Subtitle = state.LowerThird?.Subtitle ?? string.Empty;
        }
        else
        {
            Text = OnScreen;
        }
    }

    private bool CanSubmit() => !string.IsNullOrWhiteSpace(Text);

    /// <summary>Shows the input on its output (name and role, notice and message on the audience and stream outputs, the stage message on the stage).</summary>
    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private void Submit()
    {
        string text = Text.Trim();
        ShowCommand command = Kind switch
        {
            PromptKind.LowerThird => new LowerThirdShow(text, string.IsNullOrWhiteSpace(Subtitle) ? null : Subtitle.Trim()),
            PromptKind.StageMessage => new StageMessage(text),
            PromptKind.Announcement => new AnnouncementShow(null, text),
            _ => new MessageShow(text),
        };
        _show.Execute(command, CommandOrigin.Operator);
        _close();
    }

    /// <summary>Takes this input's layer off the screen. What was typed stays, so that it can be shown again.</summary>
    [RelayCommand(CanExecute = nameof(IsOn))]
    private void ClearOutput()
    {
        ShowCommand command = Kind switch
        {
            PromptKind.LowerThird => new OutputClear(ClearLayer.LowerThird),
            PromptKind.StageMessage => new StageMessage(string.Empty),
            PromptKind.Announcement => new OutputClear(ClearLayer.Announcement),
            _ => new OutputClear(ClearLayer.Message),
        };
        _show.Execute(command, CommandOrigin.Operator);
        _close();
    }

    /// <summary>Leaves the input without changing anything.</summary>
    [RelayCommand]
    private void Cancel() => _close();
}
