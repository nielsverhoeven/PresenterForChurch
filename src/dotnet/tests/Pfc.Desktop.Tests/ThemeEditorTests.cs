// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Pfc.Desktop.Controls;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Desktop.Views;
using Pfc.Domain;
using Pfc.Domain.ThemeEditing;

namespace Pfc.Desktop.Tests;

/// <summary>The theme editor: blocks, undo, unsaved changes, kinds, and the canvas with mouse and keys.</summary>
public class ThemeEditorTests
{
    private static async Task<ThemesViewModel> OpenAsync(TestEnv env)
    {
        var vm = new ThemesViewModel(env.Db, new ImmediateUiDispatcher(), _ => { }, env.Picker);
        await vm.LoadAsync();
        await env.WaitForUiAsync(() => vm.PreviewTheme.Id != 0);
        return vm;
    }

    private static async Task NewAsync(TestEnv env, ThemesViewModel vm, ThemeKind kind)
    {
        ThemeTemplateViewModel template = vm.Templates.SelectMany(g => g.Templates).First(t => t.Theme.Kind == kind);
        await vm.NewThemeCommand.ExecuteAsync(template);
        await env.WaitForUiAsync(() => vm.Name == template.Name && vm.PreviewTheme.Id != 0);
    }

    [AvaloniaFact]
    public async Task An_older_theme_opens_as_blocks_and_only_becomes_one_when_it_is_changed()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        ThemesViewModel vm = await OpenAsync(env);
        Assert.False(vm.IsDirty);
        Assert.Null(vm.PreviewTheme.Blocks);
        Assert.Equal(ThemeBlockContent.Text, vm.SelectedBlock!.Content);

        vm.Name = "Only a new name";
        Assert.Null(vm.PreviewTheme.Blocks);
        vm.Nudge(5, 0);
        Assert.NotNull(vm.PreviewTheme.Blocks);
        Assert.True(vm.IsDirty);
    }

    [AvaloniaFact]
    public async Task Blocks_can_be_added_ordered_hidden_locked_copied_and_deleted()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        ThemesViewModel vm = await OpenAsync(env);
        await NewAsync(env, vm, ThemeKind.Song);
        int count = vm.CurrentBlocks.Count;
        Assert.Equal(ThemeLayout.ContentsFor(ThemeKind.Song), vm.AddOptions.Select(o => o.Value));

        vm.AddBlockCommand.Execute(ThemeBlockContent.Shape);
        Assert.Equal((count + 1, ThemeBlockContent.Shape), (vm.CurrentBlocks.Count, vm.SelectedBlock!.Content));
        Assert.Same(vm.Blocks[0], vm.SelectedRow);
        string shape = vm.SelectedBlock.Id;
        for (int i = 0; i < 10; i++)
        {
            vm.SendBackwardCommand.Execute(null);
        }

        Assert.Equal(shape, vm.CurrentBlocks[0].Id);
        Assert.Equal(shape, vm.Blocks[^1].Id);

        vm.SelectedRow!.IsLocked = true;
        BlockRect before = BlockRect.Of(vm.SelectedBlock!);
        vm.Nudge(10, 10);
        Assert.Equal(before, BlockRect.Of(vm.SelectedBlock!));
        vm.SelectedRow!.IsLocked = false;
        vm.SelectedRow!.IsShown = false;
        Assert.True(vm.SelectedBlock!.Hidden);

        vm.DuplicateBlockCommand.Execute(null);
        Assert.NotEqual(shape, vm.SelectedBlock!.Id);
        Assert.Equal(count + 2, vm.CurrentBlocks.Count);
        vm.DeleteBlockCommand.Execute(null);
        Assert.Equal(count + 1, vm.CurrentBlocks.Count);
        Assert.NotNull(vm.SelectedBlock);
    }

    [AvaloniaFact]
    public async Task Undo_and_redo_go_step_by_step_and_a_drag_is_one_step()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        ThemesViewModel vm = await OpenAsync(env);
        await NewAsync(env, vm, ThemeKind.Presentation);
        Assert.False(vm.UndoCommand.CanExecute(null));
        BlockRect start = BlockRect.Of(vm.SelectedBlock!);

        vm.BeginDrag();
        vm.DragTo(start with { X = 10 });
        vm.DragTo(start with { X = 20 });
        vm.EndDrag(cancelled: false);
        vm.Bold = !vm.Bold;
        Assert.Equal(20, vm.X);

        vm.UndoCommand.Execute(null);
        vm.UndoCommand.Execute(null);
        Assert.Equal(start, BlockRect.Of(vm.SelectedBlock!));
        Assert.False(vm.IsDirty);
        Assert.False(vm.UndoCommand.CanExecute(null));
        vm.RedoCommand.Execute(null);
        Assert.Equal(20, vm.X);

        // A drag that was cancelled leaves nothing behind.
        vm.BeginDrag();
        vm.DragTo(start with { X = 500 });
        vm.EndDrag(cancelled: true);
        Assert.Equal(20, vm.X);
    }

    [AvaloniaFact]
    public async Task Unsaved_changes_are_asked_about_before_another_theme_opens()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        ThemesViewModel vm = await OpenAsync(env);
        await NewAsync(env, vm, ThemeKind.Song);
        long song = vm.PreviewTheme.Id;
        string name = vm.Name;
        vm.Nudge(7, 0);

        vm.SelectedTheme = vm.Themes.First(t => t.Id != song);
        Assert.True(vm.IsAsking);
        Assert.Equal(song, vm.SelectedTheme!.Id);
        vm.KeepEditingCommand.Execute(null);
        Assert.False(vm.IsAsking);
        Assert.True(vm.IsDirty);

        vm.SelectedTheme = vm.Themes.First(t => t.Id != song);
        await vm.SaveAndContinueCommand.ExecuteAsync(null);
        await env.WaitForUiAsync(() => vm.PreviewTheme.Id != song && !vm.IsDirty);
        Assert.Equal(name, (await env.Db.Themes.GetAsync(song))!.Name);
        Assert.NotEqual(ThemeTemplates.For(ThemeKind.Song)[0].Theme.Blocks![0].X, (await env.Db.Themes.GetAsync(song))!.Blocks![0].X);

        bool closed = false;
        vm.CloseRequested += () => closed = true;
        vm.BackgroundColor = "#123456";
        vm.CloseCommand.Execute(null);
        Assert.False(closed);
        vm.DiscardAndContinueCommand.Execute(null);
        Assert.True(closed);
        Assert.False(vm.IsDirty);
    }

    [AvaloniaFact]
    public async Task A_theme_becomes_the_default_for_its_kind_and_that_can_be_taken_back()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        ThemesViewModel vm = await OpenAsync(env);
        long general = vm.PreviewTheme.Id;
        await NewAsync(env, vm, ThemeKind.Bible);
        long bible = vm.PreviewTheme.Id;
        Assert.Equal(Loc.Get("Edit.Theme.DefaultForBible"), vm.SetDefaultText);

        await vm.SetDefaultCommand.ExecuteAsync(null);
        await env.WaitForUiAsync(() => vm.SelectedIsKindDefault);
        Assert.Equal(general, (await env.Db.Themes.GetDefaultAsync()).Id);
        Assert.Equal(bible, (await env.Db.Themes.GetKindDefaultsAsync())[ThemeKind.Bible]);

        await env.Main.NotifyThemesChangedAsync();
        Assert.Equal(bible, env.Main.Themes.DefaultFor(ThemeKind.Bible).Id);
        Assert.Equal(general, env.Main.Themes.DefaultFor(ThemeKind.Song).Id);

        await vm.ClearDefaultCommand.ExecuteAsync(null);
        await env.WaitForUiAsync(() => vm.SelectedTheme is { IsDefault: false });
        Assert.Empty(await env.Db.Themes.GetKindDefaultsAsync());
    }

    [AvaloniaFact]
    public async Task Another_kind_takes_the_default_of_the_old_kind_away()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        ThemesViewModel vm = await OpenAsync(env);
        await NewAsync(env, vm, ThemeKind.Song);
        await vm.SetDefaultCommand.ExecuteAsync(null);
        vm.Kind = vm.KindOptions.First(k => k.Value == ThemeKind.Presentation);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Empty(await env.Db.Themes.GetKindDefaultsAsync());
    }

    [AvaloniaFact]
    public async Task Title_slides_have_a_layout_of_their_own()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        ThemesViewModel vm = await OpenAsync(env);
        Assert.False(vm.HasTitleLayout);
        vm.HasTitleLayout = true;
        Assert.True(vm.EditingTitle);
        Assert.Contains(vm.CurrentBlocks, b => b.Content == ThemeBlockContent.Title);
        IReadOnlyList<ThemeBlock> content = vm.PreviewTheme.Blocks!;
        vm.Nudge(3, 3);
        Assert.Equal(content, vm.PreviewTheme.Blocks!);
        vm.HasTitleLayout = false;
        Assert.False(vm.EditingTitle);
        vm.UndoCommand.Execute(null);
        Assert.True(vm.HasTitleLayout);
    }

    [AvaloniaFact]
    public async Task The_gallery_offers_the_themes_for_the_kind_of_the_item()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, string passage, _) = await env.BuildServiceAsync();
        long songTheme = await env.Db.Themes.SaveAsync(ThemeTemplates.For(ThemeKind.Song)[0].Theme);
        long bibleTheme = await env.Db.Themes.SaveAsync(ThemeTemplates.For(ThemeKind.Bible)[0].Theme);
        await env.Db.Themes.SetKindDefaultAsync(ThemeKind.Bible, bibleTheme);
        await env.Main.NotifyThemesChangedAsync();
        ThemeGalleryViewModel gallery = env.Main.EditWorkspace.Gallery;

        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == song);
        await env.WaitForUiAsync(() => gallery.Tiles.Any(t => t.Theme.Id == songTheme));
        Assert.DoesNotContain(gallery.Tiles, t => t.Theme.Id == bibleTheme);

        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == passage);
        await env.WaitForUiAsync(() => gallery.Tiles.Any(t => t.Theme.Id == bibleTheme));
        Assert.DoesNotContain(gallery.Tiles, t => t.Theme.Id == songTheme);
        Assert.True(gallery.Tiles[0] is { IsDefault: true, IsApplied: true } first && first.Theme.Id == bibleTheme);

        // The slides on screen use it too: the passage has no theme of its own.
        await env.WaitForUiAsync(() => env.Main.Grid.Tiles.Count > 0 && env.Main.Grid.Tiles[0].Theme.Id == bibleTheme);
    }

    [AvaloniaFact]
    public async Task On_the_canvas_a_block_follows_the_mouse_and_the_keys()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await env.Main.OpenThemesCommand.ExecuteAsync(null);
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return env.Main.EditWorkspace.Themes?.PreviewTheme.Id > 0;
            });
            ThemesViewModel vm = env.Main.EditWorkspace.Themes!;
            await NewAsync(env, vm, ThemeKind.Presentation);
            Shots.Settle();
            ThemeCanvas canvas = window.EditWorkspace.GetVisualDescendants().OfType<ThemeCanvas>().Single();
            Rect slide = canvas.Slide;
            double scale = slide.Width / ThemeLayout.CanvasWidth;
            Point At(double x, double y) => canvas.TranslatePoint(new Point(slide.X + (x * scale), slide.Y + (y * scale)), window)!.Value;

            // Select the title, move it without guides, then resize it with the handle at the right.
            ThemeBlock title = vm.CurrentBlocks.Single(b => b.Content == ThemeBlockContent.Title);
            window.MouseDown(At(title.X + 100, title.Y + 60), MouseButton.Left);
            window.MouseMove(At(title.X + 200, title.Y + 160), RawInputModifiers.Alt | RawInputModifiers.LeftMouseButton);
            window.MouseUp(At(title.X + 200, title.Y + 160), MouseButton.Left);
            ThemeBlock moved = vm.SelectedBlock!;
            Assert.Equal(title.Id, moved.Id);
            Assert.InRange(moved.X, title.X + 95, title.X + 105);
            Assert.InRange(moved.Y, title.Y + 95, title.Y + 105);
            Assert.Equal((title.Width, title.Height), (moved.Width, moved.Height));

            window.MouseDown(At(moved.X + moved.Width, moved.Y + (moved.Height / 2)), MouseButton.Left);
            window.MouseMove(At(moved.X + moved.Width - 500, moved.Y), RawInputModifiers.Alt | RawInputModifiers.LeftMouseButton);
            window.MouseUp(At(moved.X + moved.Width - 500, moved.Y), MouseButton.Left);
            Assert.InRange(vm.SelectedBlock!.Width, title.Width - 505, title.Width - 495);
            Assert.Equal(moved.X, vm.SelectedBlock.X);

            // Escape during a drag puts the block back.
            double x = vm.SelectedBlock.X;
            window.MouseDown(At(x + 50, moved.Y + 60), MouseButton.Left);
            window.MouseMove(At(x + 400, moved.Y + 60), RawInputModifiers.LeftMouseButton);
            Assert.NotEqual(x, vm.SelectedBlock.X);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.MouseUp(At(x + 400, moved.Y + 60), MouseButton.Left);
            Assert.Equal(x, vm.SelectedBlock.X);

            // The arrows move the block and never page the live slide.
            string? live = env.Main.Show.State.Live?.Label;
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            window.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
            Assert.Equal(x + 11, vm.SelectedBlock.X);
            Assert.Equal(live, env.Main.Show.State.Live?.Label);
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null);
            Assert.True(vm.SelectedBlock.X < x + 11);

            int count = vm.CurrentBlocks.Count;
            window.KeyPress(Key.D, RawInputModifiers.Control, PhysicalKey.D, null);
            Assert.Equal(count + 1, vm.CurrentBlocks.Count);
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            Assert.Equal(count, vm.CurrentBlocks.Count);
            window.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.S, null);
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return !vm.IsDirty;
            });

            // A number typed in the inspector: Delete there is for the text, not for the block.
            NumericUpDown field = window.EditWorkspace.GetVisualDescendants().OfType<NumericUpDown>().First();
            TextBox box = field.GetVisualDescendants().OfType<TextBox>().First();
            box.Focus();
            box.SelectAll();
            window.KeyTextInput("345");
            Assert.Equal("345", box.Text);
            Assert.Equal(345, vm.SelectedBlock!.X);
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            Assert.Equal(count, vm.CurrentBlocks.Count);

            // The list of blocks can be used as well, and the colour field takes a typed colour.
            vm.SelectedRow = vm.Blocks.First(b => b.Content == ThemeBlockContent.Text);
            Shots.Settle();
            ColorField color = window.EditWorkspace.GetVisualDescendants().OfType<ColorField>().First(c => c.IsEffectivelyVisible);
            color.SetCurrentValue(ColorField.ValueProperty, "#ABCDEF");
            Assert.Equal("#ABCDEF", vm.SelectedBlock!.Style!.Color);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Saving_keeps_the_steps_and_a_theme_with_blocks_keeps_blocks()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        ThemesViewModel vm = await OpenAsync(env);
        long id = vm.PreviewTheme.Id;
        double x = vm.SelectedBlock!.X;
        vm.Nudge(9, 0);
        await vm.SaveCommand.ExecuteAsync(null);
        await env.WaitForUiAsync(() => !vm.IsDirty);
        Assert.NotNull((await env.Db.Themes.GetAsync(id))!.Blocks);

        // The layout from before the blocks comes back as blocks.
        vm.UndoCommand.Execute(null);
        Assert.Equal(x, vm.SelectedBlock!.X);
        Assert.True(vm.IsDirty);
        await vm.SaveCommand.ExecuteAsync(null);
        await env.WaitForUiAsync(() => !vm.IsDirty);
        Assert.Equal(x, (await env.Db.Themes.GetAsync(id))!.Blocks![0].X);
    }

    [AvaloniaFact]
    public async Task Paging_keys_never_reach_the_live_slide_when_a_button_loses_the_focus()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await env.Main.OpenThemesCommand.ExecuteAsync(null);
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return env.Main.EditWorkspace.Themes?.PreviewTheme.Id > 0;
            });
            ThemesViewModel vm = env.Main.EditWorkspace.Themes!;
            await NewAsync(env, vm, ThemeKind.Presentation);
            Shots.Settle();
            string? live = env.Main.Show.State.Live?.Label;
            void Page(PhysicalKey physical, Key key)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                Shots.Settle();
                Assert.Equal(live, env.Main.Show.State.Live?.Label);
            }

            // Undo of the only step disables its own button.
            vm.Nudge(3, 0);
            Shots.Settle();
            Button undo = window.EditWorkspace.GetVisualDescendants().OfType<Button>().First(b => ReferenceEquals(b.Command, vm.UndoCommand));
            Assert.True(undo.Focus());
            vm.UndoCommand.Execute(null);
            Page(PhysicalKey.PageDown, Key.PageDown);
            Shots.Settle();
            Assert.IsType<ThemeCanvas>(window.FocusManager!.GetFocusedElement());

            // Delete on a row of the block list.
            ListBoxItem row = window.EditWorkspace.GetVisualDescendants().OfType<ListBoxItem>().First(i => i.DataContext is ThemeBlockRowViewModel && i.IsEffectivelyVisible);
            Assert.True(row.Focus());
            int count = vm.CurrentBlocks.Count;
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            Assert.Equal(count - 1, vm.CurrentBlocks.Count);
            Page(PhysicalKey.Space, Key.Space);
            Page(PhysicalKey.PageDown, Key.PageDown);

            // Nothing has the focus at all.
            window.FocusManager!.Focus(null);
            Page(PhysicalKey.PageDown, Key.PageDown);
            Page(PhysicalKey.ArrowRight, Key.Right);
            window.Close();
        }
    }
}
