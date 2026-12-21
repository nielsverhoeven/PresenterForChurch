// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;
using Pfc.Show;

namespace Pfc.Desktop.ViewModels;

/// <summary>Which quick input is open.</summary>
public enum PromptKind
{
    /// <summary>Lower third (name, role): Ctrl+L.</summary>
    LowerThird,

    /// <summary>Stage message: Ctrl+M.</summary>
    StageMessage,
}

/// <summary>The inline input bar for a lower third or a stage message. It is not a dialog: the rest of the window keeps working.</summary>
public sealed partial class PromptViewModel : ObservableObject
{
    private readonly ShowController _show;
    private readonly Action _close;

    [ObservableProperty]
    private string _text = string.Empty;

    [ObservableProperty]
    private string _subtitle = string.Empty;

    /// <summary>Creates the prompt.</summary>
    public PromptViewModel(PromptKind kind, ShowController show, Action close)
    {
        Kind = kind;
        _show = show;
        _close = close;
        if (kind == PromptKind.StageMessage)
        {
            Text = show.State.StageMessage ?? string.Empty;
        }
    }

    /// <summary>The kind of prompt.</summary>
    public PromptKind Kind { get; }

    /// <summary>True for the lower third (it has a second line).</summary>
    public bool HasSubtitle => Kind == PromptKind.LowerThird;

    /// <summary>Heading.</summary>
    public string Title => Loc.Get(Kind == PromptKind.LowerThird ? "Prompt.LowerThird" : "Prompt.StageMessage");

    /// <summary>Label of the first box.</summary>
    public string TextLabel => Loc.Get(Kind == PromptKind.LowerThird ? "Prompt.Name" : "Prompt.Message");

    /// <summary>Shows the input on the output (lower third on the audience and stream outputs, message on the stage).</summary>
    [RelayCommand]
    private void Submit()
    {
        if (Kind == PromptKind.LowerThird)
        {
            if (!string.IsNullOrWhiteSpace(Text))
            {
                _show.Execute(new LowerThirdShow(Text.Trim(), string.IsNullOrWhiteSpace(Subtitle) ? null : Subtitle.Trim()), CommandOrigin.Operator);
            }
        }
        else
        {
            _show.Execute(new StageMessage(Text.Trim()), CommandOrigin.Operator);
        }

        _close();
    }

    /// <summary>Clears the lower third or the stage message.</summary>
    [RelayCommand]
    private void ClearOutput()
    {
        _show.Execute(Kind == PromptKind.LowerThird ? new OutputClear(ClearLayer.LowerThird) : new StageMessage(string.Empty), CommandOrigin.Operator);
        Text = string.Empty;
        Subtitle = string.Empty;
        _close();
    }

    /// <summary>Closes the input without changing anything.</summary>
    [RelayCommand]
    private void Cancel() => _close();
}
