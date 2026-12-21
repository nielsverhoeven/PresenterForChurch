// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Input;
using Pfc.Desktop.Services;
using Pfc.Domain;

namespace Pfc.Desktop.Tests;

public class KeyMapTests
{
    private static KeyAction Map(Key key, KeyModifiers mods = KeyModifiers.None, FocusKind focus = FocusKind.Other, bool preview = false) =>
        KeyMap.Map(key, mods, focus, preview);

    [Theory]
    [InlineData(Key.Right)]
    [InlineData(Key.Space)]
    [InlineData(Key.PageDown)]
    public void Next_keys(Key key) => Assert.Equal(KeyCommand.Next, Map(key).Command);

    [Theory]
    [InlineData(Key.Left)]
    [InlineData(Key.PageUp)]
    public void Previous_keys(Key key) => Assert.Equal(KeyCommand.Previous, Map(key).Command);

    [Fact]
    public void Up_and_down_select_items() 
    {
        Assert.Equal(KeyCommand.NextItem, Map(Key.Down).Command);
        Assert.Equal(KeyCommand.PreviousItem, Map(Key.Up).Command);
    }

    [Theory]
    [InlineData(Key.D1, 1)]
    [InlineData(Key.D5, 5)]
    [InlineData(Key.D9, 9)]
    [InlineData(Key.NumPad3, 3)]
    public void Digits_jump_to_verses(Key key, int number)
    {
        KeyAction a = Map(key);
        Assert.Equal(KeyCommand.JumpSection, a.Command);
        Assert.Equal(SectionKind.Verse, a.Kind);
        Assert.Equal(number, a.Number);
    }

    [Fact]
    public void Zero_is_not_a_shortcut() => Assert.Equal(KeyCommand.None, Map(Key.D0).Command);

    [Fact]
    public void R_is_chorus_and_B_is_bridge()
    {
        Assert.Equal(new KeyAction(KeyCommand.JumpSection, SectionKind.Chorus, 0), Map(Key.R));
        Assert.Equal(new KeyAction(KeyCommand.JumpSection, SectionKind.Bridge, 0), Map(Key.B));
    }

    [Theory]
    [InlineData(Key.F1, KeyCommand.Blank)]
    [InlineData(Key.F2, KeyCommand.Logo)]
    [InlineData(Key.F3, KeyCommand.ClearText)]
    [InlineData(Key.F4, KeyCommand.ClearAll)]
    public void Function_keys_always_work(Key key, KeyCommand expected)
    {
        Assert.Equal(expected, Map(key, focus: FocusKind.Other).Command);
        Assert.Equal(expected, Map(key, focus: FocusKind.TextInput).Command);
    }

    [Theory]
    [InlineData(Key.Right)]
    [InlineData(Key.Left)]
    [InlineData(Key.Space)]
    [InlineData(Key.PageDown)]
    [InlineData(Key.PageUp)]
    [InlineData(Key.Up)]
    [InlineData(Key.Down)]
    [InlineData(Key.D2)]
    [InlineData(Key.R)]
    [InlineData(Key.B)]
    public void Live_shortcuts_do_not_fire_in_a_text_input(Key key) =>
        Assert.Equal(KeyCommand.None, Map(key, focus: FocusKind.TextInput).Command);

    [Fact]
    public void Ctrl_shortcuts()
    {
        Assert.Equal(KeyCommand.FocusSearch, Map(Key.F, KeyModifiers.Control).Command);
        Assert.Equal(KeyCommand.LowerThirdInput, Map(Key.L, KeyModifiers.Control).Command);
        Assert.Equal(KeyCommand.StageMessageInput, Map(Key.M, KeyModifiers.Control).Command);
        Assert.Equal(KeyCommand.FocusSearch, Map(Key.F, KeyModifiers.Control, FocusKind.TextInput).Command);
    }

    [Fact]
    public void Take_exists_in_preview_mode_only()
    {
        Assert.Equal(KeyCommand.Take, Map(Key.Enter, KeyModifiers.Control, preview: true).Command);
        Assert.Equal(KeyCommand.None, Map(Key.Enter, KeyModifiers.Control, preview: false).Command);
        Assert.Equal(KeyCommand.None, Map(Key.Enter, preview: true).Command);
    }

    [Fact]
    public void Alt_combinations_are_not_live_shortcuts()
    {
        Assert.Equal(KeyCommand.None, Map(Key.Up, KeyModifiers.Alt).Command);
        Assert.Equal(KeyCommand.None, Map(Key.Down, KeyModifiers.Alt).Command);
        Assert.Equal(KeyCommand.None, Map(Key.Right, KeyModifiers.Alt).Command);
    }

    [Fact]
    public void Shift_and_unknown_keys_do_nothing()
    {
        Assert.Equal(KeyCommand.None, Map(Key.Right, KeyModifiers.Shift).Command);
        Assert.Equal(KeyCommand.None, Map(Key.A).Command);
        Assert.Equal(KeyCommand.None, Map(Key.Enter).Command);
    }

    [Fact]
    public void Text_boxes_and_combo_boxes_count_as_text_input()
    {
        Assert.Equal(FocusKind.Other, KeyMap.Classify(null));
        Assert.Equal(FocusKind.Other, KeyMap.Classify(new object()));
    }
}
