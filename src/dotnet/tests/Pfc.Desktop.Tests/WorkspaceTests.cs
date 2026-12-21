// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Input;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Domain;
using Pfc.Show;

namespace Pfc.Desktop.Tests;

/// <summary>Workspaces, the fixed meeting points between the areas and the shortcuts that came with them.</summary>
public class WorkspaceTests
{
    private static KeyAction Map(Key key, KeyModifiers mods = KeyModifiers.Control, FocusKind focus = FocusKind.Other) =>
        KeyMap.Map(key, mods, focus, previewMode: false);

    [Theory]
    [InlineData(Key.N, KeyCommand.NewService)]
    [InlineData(Key.E, KeyCommand.EditSong)]
    [InlineData(Key.OemComma, KeyCommand.OpenSettings)]
    [InlineData(Key.D1, KeyCommand.WorkspaceShow)]
    [InlineData(Key.D2, KeyCommand.WorkspaceEdit)]
    [InlineData(Key.D3, KeyCommand.WorkspaceBible)]
    [InlineData(Key.NumPad2, KeyCommand.WorkspaceEdit)]
    public void New_ctrl_shortcuts_are_mapped_also_from_a_text_field(Key key, KeyCommand expected)
    {
        Assert.Equal(expected, Map(key).Command);
        Assert.Equal(expected, Map(key, focus: FocusKind.TextInput).Command);
        Assert.Equal(expected, Map(key, KeyModifiers.Meta).Command);
    }

    [Fact]
    public void Digits_without_ctrl_still_jump_to_verses_and_other_ctrl_keys_do_nothing()
    {
        Assert.Equal(KeyCommand.JumpSection, Map(Key.D1, KeyModifiers.None).Command);
        Assert.Equal(KeyCommand.None, Map(Key.D4).Command);
        Assert.Equal(KeyCommand.None, Map(Key.N, KeyModifiers.Control | KeyModifiers.Shift).Command);
        Assert.Equal(KeyCommand.None, Map(Key.E, KeyModifiers.Alt).Command);
    }

    /// <summary>An open menu owns the arrows, Space and the letters; F1 to F4 keep working.</summary>
    [Fact]
    public void An_open_menu_takes_the_keys_that_would_page_the_live_slide()
    {
        // An item without a menu bar above it (context menu, flyout) only has the focus while its menu is open.
        FocusKind menu = KeyMap.Classify(new Avalonia.Controls.MenuItem());
        Assert.Equal(FocusKind.TextInput, menu);
        Assert.Equal(KeyCommand.None, Map(Key.Space, KeyModifiers.None, menu).Command);
        Assert.Equal(KeyCommand.None, Map(Key.Right, KeyModifiers.None, menu).Command);
        Assert.Equal(KeyCommand.None, Map(Key.Down, KeyModifiers.None, menu).Command);
        Assert.Equal(KeyCommand.None, Map(Key.R, KeyModifiers.None, menu).Command);
        Assert.Equal(KeyCommand.Blank, Map(Key.F1, KeyModifiers.None, menu).Command);
        Assert.Equal(KeyCommand.ClearAll, Map(Key.F4, KeyModifiers.None, menu).Command);
    }

    [Fact]
    public async Task Show_is_the_workspace_and_the_others_wait_for_their_package()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        MainViewModel main = env.Main;
        Assert.Equal(WorkspaceKind.Show, main.CurrentWorkspace);
        Assert.True(main.IsShowWorkspace);
        Assert.Equal([WorkspaceKind.Show, WorkspaceKind.Edit, WorkspaceKind.Bible], main.Workspaces.Select(w => w.Kind));

        // A workspace that is not built is not reachable: not by its shortcut and not by the command (the property has no public setter).
        Assert.False(typeof(MainViewModel).GetProperty(nameof(MainViewModel.CurrentWorkspace))!.SetMethod!.IsPublic);
        foreach (IWorkspaceViewModel workspace in main.Workspaces.Where(w => !w.IsAvailable))
        {
            Assert.False(main.SelectWorkspace(workspace.Kind));
            main.OpenWorkspaceCommand.Execute(workspace.Kind);
            Assert.Equal(WorkspaceKind.Show, main.CurrentWorkspace);
        }

        // Ctrl+2 and Ctrl+3 open their workspace once it is built, and do nothing before that.
        main.Handle(new KeyAction(KeyCommand.WorkspaceEdit));
        Assert.Equal(main.EditWorkspace.IsAvailable ? WorkspaceKind.Edit : WorkspaceKind.Show, main.CurrentWorkspace);
        main.Handle(new KeyAction(KeyCommand.WorkspaceShow));
        main.Handle(new KeyAction(KeyCommand.WorkspaceBible));
        Assert.Equal(main.BibleWorkspace.IsAvailable ? WorkspaceKind.Bible : WorkspaceKind.Show, main.CurrentWorkspace);
        main.Handle(new KeyAction(KeyCommand.WorkspaceShow));
        Assert.True(main.IsShowWorkspace);
        Assert.False(main.IsEditWorkspace || main.IsBibleWorkspace);
    }

    [Fact]
    public async Task Changing_the_workspace_never_changes_what_is_live()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await env.Main.Workspace.AddItemAsync(new SongItem(env.Song1, "Standard"));
        string item = env.Show.State.Service!.Items[0].ItemId;
        env.Show.Execute(new SlideGoto(item, 1), CommandOrigin.Operator);
        SlideRef? live = env.Show.State.Live;
        Assert.NotNull(live);
        foreach (WorkspaceKind kind in Enum.GetValues<WorkspaceKind>())
        {
            env.Main.SelectWorkspace(kind);
            Assert.Equal(live, env.Show.State.Live);
        }
    }

    [Fact]
    public async Task Settings_pages_open_the_window_of_that_page()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await env.Main.OpenSettings(SettingsPage.Outputs);
        Assert.IsType<OutputsViewModel>(env.Screens.Shown[^1]);
        await env.Main.OpenSettings(SettingsPage.Phones);
        await TestEnv.WaitForAsync(() => env.Screens.Shown[^1] is RemoteViewModel);
        foreach (SettingsPage page in new[] { SettingsPage.General, SettingsPage.Slides, SettingsPage.Import, SettingsPage.Ccli, SettingsPage.Logs })
        {
            int before = env.Screens.Shown.Count;
            await env.Main.OpenSettings(page);
            Assert.Equal(before + 1, env.Screens.Shown.Count);
            Assert.IsType<SettingsViewModel>(env.Screens.Shown[^1]);
        }

        // The commands of version 0.1 go through the same meeting point.
        env.Main.OpenOutputsCommand.Execute(null);
        Assert.IsType<OutputsViewModel>(env.Screens.Shown[^1]);
        env.Main.Handle(new KeyAction(KeyCommand.OpenSettings));
        Assert.IsType<SettingsViewModel>(env.Screens.Shown[^1]);
    }

    [Fact]
    public async Task Ctrl_N_makes_a_service_and_Ctrl_E_edits_the_selected_song_or_does_nothing()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        int services = env.Main.ServicePanel.Services.Count;
        env.Main.Handle(new KeyAction(KeyCommand.NewService));
        await TestEnv.WaitForAsync(() => env.Main.ServicePanel.Services.Count == services + 1);

        // No song selected: the shortcut does nothing.
        await env.Main.Workspace.AddItemAsync(new TextSlidesItem("Welcome", ["Welcome"]));
        env.Show.Execute(new ItemSelect(env.Show.State.Service!.Items[0].ItemId), CommandOrigin.Operator);
        await env.Main.EditSelectedSongCommand.ExecuteAsync(null);
        Assert.Null(env.Main.EditWorkspace.Song);
        Assert.True(env.Main.IsShowWorkspace);

        await env.Main.Workspace.AddItemAsync(new SongItem(env.Song1, "Standard"));
        env.Show.Execute(new ItemSelect(env.Show.State.Service!.Items[1].ItemId), CommandOrigin.Operator);
        env.Main.Handle(new KeyAction(KeyCommand.EditSong));
        // The song opens in the Edit workspace of the main window, not in a window of its own.
        await TestEnv.WaitForAsync(() => env.Main.EditWorkspace.Song is not null);
        Assert.Equal(env.Song1, env.Main.EditWorkspace.Song!.SongId);
        Assert.True(env.Main.IsEditWorkspace);
        Assert.DoesNotContain(env.Screens.Shown, s => s is SongEditorViewModel);
    }

    [Fact]
    public void A_secondary_window_does_not_pass_on_the_shortcuts_of_the_main_window()
    {
        foreach (KeyCommand command in Enum.GetValues<KeyCommand>())
        {
            bool mainOnly = command is KeyCommand.NewService or KeyCommand.EditSong or KeyCommand.OpenSettings
                or KeyCommand.WorkspaceShow or KeyCommand.WorkspaceEdit or KeyCommand.WorkspaceBible;
            Assert.Equal(mainOnly, KeyMap.IsMainWindowOnly(command));
        }
    }

    [Fact]
    public async Task Search_brings_a_hidden_source_panel_back()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        env.Prefs.SourcePanelVisible = false;
        int asked = 0;
        env.Main.Library.SearchFocusRequested += () => asked++;
        env.Main.Handle(new KeyAction(KeyCommand.FocusSearch));
        Assert.True(env.Main.ShowSourcePanel);
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task Exit_asks_the_window_to_close()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        int asked = 0;
        env.Main.ExitRequested += () => asked++;
        env.Main.ExitCommand.Execute(null);
        Assert.Equal(1, asked);
    }
}
