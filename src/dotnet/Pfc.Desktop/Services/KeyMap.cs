// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Input;
using Pfc.Domain;

namespace Pfc.Desktop.Services;

/// <summary>What has keyboard focus, as far as the shortcuts care.</summary>
public enum FocusKind
{
    /// <summary>Nothing special: a list, a button, the window itself.</summary>
    Other,

    /// <summary>A control that consumes typing and arrow keys (text box, combo box, number box).</summary>
    TextInput,
}

/// <summary>The action a key press maps to.</summary>
public enum KeyCommand
{
    /// <summary>The key is not a shortcut.</summary>
    None,
    Next,
    Previous,
    NextItem,
    PreviousItem,
    JumpSection,
    Blank,
    Logo,
    ClearText,
    ClearAll,
    FocusSearch,
    LowerThirdInput,
    StageMessageInput,
    Take,
}

/// <summary>A mapped shortcut. <see cref="Kind"/> and <see cref="Number"/> are used for <see cref="KeyCommand.JumpSection"/> only.</summary>
public readonly record struct KeyAction(KeyCommand Command, SectionKind Kind = SectionKind.Verse, int Number = 0)
{
    /// <summary>No shortcut.</summary>
    public static KeyAction None => new(KeyCommand.None);
}

/// <summary>The shortcut table of <c>design/02-operator-ui.md</c> as one pure function.</summary>
public static class KeyMap
{
    /// <summary>
    /// Maps a key press to an action. Live shortcuts (navigation, section jumps, R, B) do nothing while a text input has focus;
    /// F1–F4 and the Ctrl shortcuts always work. <c>Ctrl+Enter</c> (Take) only exists in preview mode.
    /// </summary>
    public static KeyAction Map(Key key, KeyModifiers modifiers, FocusKind focus, bool previewMode)
    {
        bool ctrl = modifiers.HasFlag(KeyModifiers.Control) || modifiers.HasFlag(KeyModifiers.Meta);
        bool other = modifiers.HasFlag(KeyModifiers.Alt) || modifiers.HasFlag(KeyModifiers.Shift);

        if (ctrl && !other)
        {
            return key switch
            {
                Key.F => new KeyAction(KeyCommand.FocusSearch),
                Key.L => new KeyAction(KeyCommand.LowerThirdInput),
                Key.M => new KeyAction(KeyCommand.StageMessageInput),
                Key.Enter when previewMode => new KeyAction(KeyCommand.Take),
                _ => KeyAction.None,
            };
        }

        if (modifiers.HasFlag(KeyModifiers.Alt) || ctrl)
        {
            return KeyAction.None;
        }

        // F1-F4 work from anywhere, also from a text box.
        switch (key)
        {
            case Key.F1:
                return new KeyAction(KeyCommand.Blank);
            case Key.F2:
                return new KeyAction(KeyCommand.Logo);
            case Key.F3:
                return new KeyAction(KeyCommand.ClearText);
            case Key.F4:
                return new KeyAction(KeyCommand.ClearAll);
        }

        if (focus == FocusKind.TextInput || modifiers.HasFlag(KeyModifiers.Shift))
        {
            return KeyAction.None;
        }

        switch (key)
        {
            case Key.Right:
            case Key.Space:
            case Key.PageDown:
                return new KeyAction(KeyCommand.Next);
            case Key.Left:
            case Key.PageUp:
                return new KeyAction(KeyCommand.Previous);
            case Key.Down:
                return new KeyAction(KeyCommand.NextItem);
            case Key.Up:
                return new KeyAction(KeyCommand.PreviousItem);
            case Key.R:
                return new KeyAction(KeyCommand.JumpSection, SectionKind.Chorus, 0);
            case Key.B:
                return new KeyAction(KeyCommand.JumpSection, SectionKind.Bridge, 0);
        }

        int digit = key switch
        {
            >= Key.D1 and <= Key.D9 => key - Key.D0,
            >= Key.NumPad1 and <= Key.NumPad9 => key - Key.NumPad0,
            _ => 0,
        };

        return digit > 0 ? new KeyAction(KeyCommand.JumpSection, SectionKind.Verse, digit) : KeyAction.None;
    }

    /// <summary>Classifies the focused control.</summary>
    public static FocusKind Classify(object? focused) =>
        focused is Avalonia.Controls.TextBox or Avalonia.Controls.ComboBox or Avalonia.Controls.NumericUpDown or Avalonia.Controls.Slider
            ? FocusKind.TextInput
            : FocusKind.Other;
}
