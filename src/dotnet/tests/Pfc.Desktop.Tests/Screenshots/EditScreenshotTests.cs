// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Pfc.Desktop.ViewModels;
using Pfc.Desktop.Views;
using Pfc.Desktop.Views.Edit;
using Pfc.Domain;

namespace Pfc.Desktop.Tests;

/// <summary>The Edit workspace: the song editor, the theme editor and the theme gallery, in every language and at both window sizes.</summary>
public class EditScreenshotTests
{
    [AvaloniaTheory]
    [InlineData("en", 1600, 900)]
    [InlineData("nl", 1600, 900)]
    [InlineData("de", 1600, 900)]
    [InlineData("fr", 1600, 900)]
    [InlineData("en", 1000, 700)]
    [InlineData("de", 1000, 700)]
    public async Task Song_editor_and_themes_render(string language, int width, int height)
    {
        (TestEnv env, MainWindow window, WindowScreenService screens) = await Shots.OpenAsync(language, width, height);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            string size = width + "-" + language;

            // Nothing open yet.
            Assert.True(env.Main.SelectWorkspace(WorkspaceKind.Edit));
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return env.Main.EditWorkspace.Song is not null;
            });

            // The song of the selected item opened by itself; type in it so that the unsaved mark shows.
            SongEditorViewModel editor = env.Main.EditWorkspace.Song!;
            Assert.Equal(env.Song1, editor.SongId);
            editor.LyricsText += "\n" + SongLyrics.Heading(SectionKind.Verse, 3, null) + "\nan invented new line\nand another one\n";
            Shots.Settle();
            Assert.True(window.EditWorkspace.IsVisible);
            Assert.False(window.Slides.IsVisible);
            Assert.Equal(width >= 1180, window.LiveColumn.IsVisible);
            Assert.Equal(editor.Slides.Count, window.EditWorkspace.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Name == "SlideList").ItemCount);
            Shots.Shot(window, "edit-song-" + size);

            // A second song asked for while this one has unsaved changes: the bar.
            await env.Main.OpenSongEditorAsync(env.Song2);
            Shots.Settle();
            Assert.Equal(PendingEdit.OpenSong, env.Main.EditWorkspace.Pending);
            Shots.Shot(window, "edit-song-unsaved-bar-" + size);
            env.Main.EditWorkspace.KeepEditingCommand.Execute(null);

            // The theme editor in the same workspace.
            await env.Main.OpenThemesCommand.ExecuteAsync(null);
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return env.Main.EditWorkspace.Themes?.SelectedTheme is not null && env.Main.EditWorkspace.Themes.PreviewTheme.Id != 0;
            });
            Assert.NotEmpty(window.EditWorkspace.GetVisualDescendants().OfType<ThemeEditorView>());
            Shots.Shot(window, "edit-themes-" + size);

            // A theme per kind, from the first template; the last one also with its layout for title slides.
            ThemesViewModel themeEditor = env.Main.EditWorkspace.Themes!;
            foreach (ThemeKind kind in new[] { ThemeKind.Song, ThemeKind.Bible, ThemeKind.Presentation })
            {
                ThemeTemplateViewModel template = themeEditor.Templates.SelectMany(g => g.Templates).Last(t => t.Theme.Kind == kind);
                await themeEditor.NewThemeCommand.ExecuteAsync(template);
                await env.WaitForUiAsync(() =>
                {
                    Shots.Settle();
                    return themeEditor.Name == template.Name && themeEditor.Blocks.Count > 0;
                });
                Shots.Shot(window, "edit-theme-" + kind.ToString().ToLowerInvariant() + "-" + size);
            }

            Button newTheme = window.EditWorkspace.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "NewThemeButton");
            newTheme.Flyout!.ShowAt(newTheme);
            Shots.Settle();
            Shots.Shot(window, "edit-theme-templates-" + size);
            newTheme.Flyout.Hide();

            themeEditor.InspectorPage = 1;
            themeEditor.EditingTitle = themeEditor.HasTitleLayout;
            Shots.Settle();
            Shots.Shot(window, "edit-theme-title-" + size);
            themeEditor.CloseCommand.Execute(null);
            Assert.False(env.Main.EditWorkspace.IsThemesMode);

            // Back to the song: the unsaved text is still there.
            env.Main.SelectWorkspace(WorkspaceKind.Show);
            env.Main.SelectWorkspace(WorkspaceKind.Edit);
            env.Main.EditWorkspace.ShowSongsCommand.Execute(null);
            Shots.Settle();
            Assert.Same(editor, env.Main.EditWorkspace.Song);
            Assert.True(editor.IsDirty);

            // The gallery in the popover of the Themes button.
            env.Main.SelectWorkspace(WorkspaceKind.Show);
            Button themes = window.Toolbar.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ThemesButton");
            themes.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Shots.Settle();
            Assert.True(FlyoutBase.GetAttachedFlyout(themes)!.IsOpen);
            Assert.NotEmpty(env.Main.EditWorkspace.Gallery.Tiles);
            Shots.Shot(window, "edit-theme-gallery-" + size);
            FlyoutBase.GetAttachedFlyout(themes)!.Hide();

            Assert.Empty(screens.OpenWindows);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_empty_workspace_offers_a_new_song()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            Assert.True(env.Main.SelectWorkspace(WorkspaceKind.Edit));
            Shots.Settle();
            Assert.True(env.Main.EditWorkspace.ShowEmpty);
            Shots.Shot(window, "edit-empty-1600-en");
            window.Close();
        }
    }
}
