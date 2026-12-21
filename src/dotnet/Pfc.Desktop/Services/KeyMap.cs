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

    /// <summary>
    /// A list that moves its own selection with the up and down arrows (a list box with the class <see cref="KeyMap.ArrowListClass"/>).
    /// Only those two keys stay with the list; the paging keys keep working.
    /// </summary>
    List,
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

    /// <summary>Ctrl+N: a new service.</summary>
    NewService,

    /// <summary>Ctrl+E: edit the song of the selected item.</summary>
    EditSong,

    /// <summary>Ctrl+, : the settings.</summary>
    OpenSettings,

    /// <summary>Ctrl+1: the Show workspace.</summary>
    WorkspaceShow,

    /// <summary>Ctrl+2: the Edit workspace.</summary>
    WorkspaceEdit,

    /// <summary>Ctrl+3: the Bible workspace.</summary>
    WorkspaceBible,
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
    /// F1–F4 and the Ctrl shortcuts always work. <c>Ctrl+Enter</c> (Take) only exists in preview mode. A shortcut whose
    /// function is not available (a workspace that is not built yet, no song selected) is mapped here and does nothing in the view model.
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
                Key.N => new KeyAction(KeyCommand.NewService),
                Key.E => new KeyAction(KeyCommand.EditSong),
                Key.OemComma => new KeyAction(KeyCommand.OpenSettings),
                Key.D1 or Key.NumPad1 => new KeyAction(KeyCommand.WorkspaceShow),
                Key.D2 or Key.NumPad2 => new KeyAction(KeyCommand.WorkspaceEdit),
                Key.D3 or Key.NumPad3 => new KeyAction(KeyCommand.WorkspaceBible),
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
            case Key.Down when focus != FocusKind.List:
                return new KeyAction(KeyCommand.NextItem);
            case Key.Up when focus != FocusKind.List:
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

    /// <summary>
    /// Classifies the focused control. An open menu consumes arrows, Space and letters like a text input does. A menu bar
    /// that is closed again does not, although its item keeps the focus after a click: the paging keys must work again at once.
    /// </summary>
    public static FocusKind Classify(object? focused) =>
        focused is Avalonia.Controls.TextBox or Avalonia.Controls.ComboBox or Avalonia.Controls.NumericUpDown or Avalonia.Controls.Slider
        || IsOpenMenu(focused)
            ? FocusKind.TextInput
            : IsArrowList(focused) ? FocusKind.List : FocusKind.Other;

    /// <summary>The class of a list box whose rows are not service items: up and down move in that list, not in the service.</summary>
    public const string ArrowListClass = "arrows";

    private static bool IsArrowList(object? focused) =>
        focused is Avalonia.Visual visual
        && Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<Avalonia.Controls.ListBox>(visual, true) is { } list
        && list.Classes.Contains(ArrowListClass);

    /// <summary>
    /// True for a shortcut that only makes sense in the main window (new service, edit song, settings, workspaces). A secondary
    /// window does not pass these on: they would change the main window behind it without the operator seeing it.
    /// </summary>
    public static bool IsMainWindowOnly(KeyCommand command) =>
        command is KeyCommand.NewService or KeyCommand.EditSong or KeyCommand.OpenSettings
            or KeyCommand.WorkspaceShow or KeyCommand.WorkspaceEdit or KeyCommand.WorkspaceBible;

    private static bool IsOpenMenu(object? focused)
    {
        if (focused is Avalonia.Controls.MenuItem item)
        {
            // An item of the menu bar counts while the bar is open; an item of a context menu or a flyout is only focused while that is open.
            Avalonia.Controls.Menu? bar = Avalonia.LogicalTree.LogicalExtensions.FindLogicalAncestorOfType<Avalonia.Controls.Menu>(item);
            return bar is null || bar.IsOpen;
        }

        return focused is Avalonia.Controls.Menu { IsOpen: true };
    }
}
