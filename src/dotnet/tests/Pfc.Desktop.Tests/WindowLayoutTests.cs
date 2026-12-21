// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Pfc.Desktop.Controls;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Desktop.Views;
using Pfc.Desktop.Views.Live;
using Pfc.Desktop.Views.Shell;
using Pfc.Desktop.Views.Slides;
using Pfc.Desktop.Views.Sources;
using Pfc.Show;

namespace Pfc.Desktop.Tests;

/// <summary>
/// The main window after it was cut into views: every area is there, every function of version 0.1 is still reachable, the
/// side panels follow the preferences and the window-level key handler still is the one place where keys become commands.
/// </summary>
public class WindowLayoutTests
{
    private static T Named<T>(Control root, string name)
        where T : Control =>
        root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name)
        ?? root.FindControl<T>(name)
        ?? throw new Xunit.Sdk.XunitException($"No {typeof(T).Name} named {name} in {root.GetType().Name}");

    private static void Press(MainWindow window, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = window });
        Shots.Settle();
    }

    [AvaloniaFact]
    public async Task The_window_is_made_of_one_view_per_area()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            Assert.IsType<MenuBarView>(window.MenuBar);
            Assert.IsType<ToolbarView>(window.Toolbar);
            Assert.IsType<BannersView>(window.Banners);
            Assert.IsType<SourcesView>(window.Sources);
            Assert.IsType<SlidesView>(window.Slides);
            Assert.IsType<LiveColumnView>(window.LiveColumn);
            Assert.IsType<LiveStripView>(window.LiveStrip);
            Assert.IsType<PreviewColumnView>(window.PreviewColumn);
            Assert.IsType<StatusBarView>(window.StatusBar);
            Assert.IsType<Pfc.Desktop.Views.Edit.EditWorkspaceView>(window.EditWorkspace);
            Assert.IsType<Pfc.Desktop.Views.Bible.BibleWorkspaceView>(window.BibleWorkspace);

            // Read left to right: sources, slides, live; bars above and below over the full width.
            Assert.True(window.Sources.IsVisible && window.Slides.IsVisible && window.LiveColumn.IsVisible);
            Assert.False(window.EditWorkspace.IsVisible || window.BibleWorkspace.IsVisible || window.LiveStrip.IsVisible);
            Assert.Equal(1600, window.MenuBar.Bounds.Width);
            Assert.Equal(1600, window.Toolbar.Bounds.Width);
            Assert.Equal(1600, window.StatusBar.Bounds.Width);
            Assert.Equal(UiPreferences.DefaultSourcePanelWidth, window.Sources.Bounds.Width);
            Assert.Equal(UiPreferences.DefaultLiveColumnWidth, window.LiveColumn.Bounds.Width);
            // Panels touch: only a 1 px line between them.
            Assert.Equal(1600 - UiPreferences.DefaultSourcePanelWidth - UiPreferences.DefaultLiveColumnWidth - 2, window.Slides.Bounds.Width);
            window.Close();
        }
    }

    /// <summary>Accept of UX0: every function of version 0.1 is still reachable.</summary>
    [AvaloniaFact]
    public async Task Every_function_of_version_0_1_has_its_control()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            MainViewModel vm = env.Main;

            // Sources: service picker, service list with move and remove, library search and the four tabs.
            Assert.NotNull(Named<Button>(window.Sources, "ServiceButton").Flyout);
            Assert.Same(vm.ServicePanel.Items, Named<ListBox>(window.Sources, "ServiceList").ItemsSource);
            Assert.NotNull(Named<TextBox>(window.Sources, "SearchBox"));
            Assert.Same(vm.Library.Songs, Named<ListBox>(window.Sources, "SongList").ItemsSource);
            Assert.Equal(4, window.Sources.GetVisualDescendants().OfType<TabControl>().Single().ItemCount);
            Button[] sourceButtons = [.. window.Sources.GetVisualDescendants().OfType<Button>()];
            Assert.Contains(sourceButtons, b => ReferenceEquals(b.Command, vm.ServicePanel.MoveUpCommand));
            Assert.Contains(sourceButtons, b => ReferenceEquals(b.Command, vm.ServicePanel.MoveDownCommand));
            Assert.Contains(sourceButtons, b => ReferenceEquals(b.Command, vm.ServicePanel.RemoveSelectedCommand));
            Assert.Contains(sourceButtons, b => ReferenceEquals(b.Command, vm.Library.AddSongCommand));
            Assert.Contains(sourceButtons, b => ReferenceEquals(b.Command, vm.Library.EditSongCommand));
            Assert.Contains(sourceButtons, b => ReferenceEquals(b.Command, vm.Library.NewSongCommand));

            // Slides: one tile per slide, the sizes, edit song, the arrangement.
            Assert.Equal(6, window.Slides.GetVisualDescendants().OfType<SlideThumbnail>().Count());
            Assert.True(Named<ToggleButton>(window.Slides, "SizeM").IsChecked);
            Assert.NotNull(Named<ListBox>(window.Slides, "SequenceList"));
            Button[] slideButtons = [.. window.Slides.GetVisualDescendants().OfType<Button>()];
            Assert.Contains(slideButtons, b => ReferenceEquals(b.Command, vm.EditSelectedSongCommand));
            Assert.Contains(slideButtons, b => ReferenceEquals(b.Command, vm.Grid.Arrangement!.SaveCommand));
            Assert.Contains(slideButtons, b => ReferenceEquals(b.Command, vm.Grid.Arrangement!.MoveLeftCommand));
            Assert.Contains(slideButtons, b => ReferenceEquals(b.Command, vm.Grid.Arrangement!.RemoveEntryCommand));

            // Live: the three outputs and the four output buttons, next to the picture they change.
            Assert.Equal(3, window.LiveColumn.GetVisualDescendants().OfType<OutputView>().Count());
            Button[] liveButtons = [.. window.LiveColumn.GetVisualDescendants().OfType<Button>()];
            Assert.Contains(liveButtons, b => ReferenceEquals(b.Command, vm.BlankCommand));
            Assert.Contains(liveButtons, b => ReferenceEquals(b.Command, vm.LogoCommand));
            Assert.Contains(liveButtons, b => ReferenceEquals(b.Command, vm.ClearTextCommand));
            Assert.Contains(liveButtons, b => ReferenceEquals(b.Command, vm.ClearAllCommand));

            // Shell: the four screens are in the tool bar and in the menu, the status bar opens the details.
            Button[] tools = [.. window.Toolbar.GetVisualDescendants().OfType<Button>()];
            Assert.Contains(tools, b => ReferenceEquals(b.Command, vm.SearchCommand));
            Assert.Contains(tools, b => ReferenceEquals(b.Command, vm.OpenOutputsCommand));
            Assert.Contains(tools, b => ReferenceEquals(b.Command, vm.OpenRemoteCommand));
            Assert.Contains(tools, b => ReferenceEquals(b.Command, vm.OpenSettingsCommand));
            Assert.NotNull(Named<Button>(window.Toolbar, "ThemesButton"));
            MenuItem[] menus = [.. window.MenuBar.GetVisualDescendants().OfType<Menu>().Single().Items.OfType<MenuItem>()];
            MenuItem[] items = [.. menus.SelectMany(m => m.Items.OfType<MenuItem>())];
            Assert.Equal(3, menus.Length);
            Assert.Contains(items, i => ReferenceEquals(i.Command, vm.OpenSettingsCommand));
            Assert.Contains(items, i => ReferenceEquals(i.Command, vm.OpenOutputsCommand));
            Assert.Contains(items, i => ReferenceEquals(i.Command, vm.OpenRemoteCommand));
            Assert.Contains(items, i => ReferenceEquals(i.Command, vm.OpenThemesCommand));
            Assert.Contains(items, i => ReferenceEquals(i.Command, vm.ExitCommand));
            // Nothing dead: every menu item and every tool bar button has a command or opens something.
            Assert.All(items, i => Assert.NotNull(i.Command));
            Assert.All(tools.Where(b => b.Name != "ThemesButton"), b => Assert.NotNull(b.Command));
            Button[] status = [.. window.StatusBar.GetVisualDescendants().OfType<Button>()];
            Assert.Equal(7, status.Length);
            Assert.All(status, b => Assert.NotNull(b.Command));

            // The workspaces that are not built are not offered.
            int offered = tools.Count(b => ReferenceEquals(b.Command, vm.OpenWorkspaceCommand) && b.IsVisible);
            Assert.Equal(vm.Workspaces.Count(w => w.IsAvailable), offered);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_themes_button_opens_the_themes_until_the_gallery_is_built()
    {
        (TestEnv env, MainWindow window, WindowScreenService screens) = await Shots.OpenAsync("en");
        await using (env)
        {
            Button themes = Named<Button>(window.Toolbar, "ThemesButton");
            themes.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            if (!EditWorkspaceViewModel.IsThemeGalleryAvailable)
            {
                await TestEnv.WaitForAsync(() =>
                {
                    Shots.Settle();
                    return screens.Last?.ScreenViewModel is ThemesViewModel;
                });
                screens.Last!.Close();
            }

            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Keys_still_become_commands_in_the_window_and_nowhere_else()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            string song = env.Show.State.SelectedItemId!;
            Assert.Equal(1, env.Show.State.Live!.Index);
            Press(window, Key.Right);
            Assert.Equal(2, env.Show.State.Live!.Index);
            Press(window, Key.PageUp);
            Assert.Equal(1, env.Show.State.Live!.Index);
            Press(window, Key.F1);
            Assert.True(env.Show.State.Blank);
            Press(window, Key.F1);
            Assert.False(env.Show.State.Blank);

            // Ctrl+F puts the cursor in the search field of the sources view; typing there never pages.
            Press(window, Key.F, KeyModifiers.Control);
            TextBox search = Named<TextBox>(window.Sources, "SearchBox");
            Assert.True(search.IsFocused);
            Press(window, Key.Right);
            Press(window, Key.Space);
            Assert.Equal(1, env.Show.State.Live!.Index);
            Press(window, Key.F2);
            Assert.True(env.Show.State.Logo);

            // Ctrl+M opens the prompt in the banners view with the cursor in it; Escape closes it.
            Press(window, Key.M, KeyModifiers.Control);
            Assert.NotNull(env.Main.Prompt);
            Assert.True(Named<TextBox>(window.Banners, "PromptText").IsFocused);
            Press(window, Key.Escape);
            Assert.Null(env.Main.Prompt);
            Assert.Equal(song, env.Show.State.Live!.ItemId);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Side_panels_follow_the_preferences()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            env.Prefs.SourcePanelWidth = 400;
            env.Prefs.LiveColumnWidth = 500;
            Shots.Settle();
            Assert.Equal(400, window.Sources.Bounds.Width);
            Assert.Equal(500, window.LiveColumn.Bounds.Width);

            env.Prefs.SourcePanelVisible = false;
            Shots.Settle();
            Assert.False(window.Sources.IsVisible);
            Assert.Equal(1600 - 500 - 1, window.Slides.Bounds.Width);

            env.Prefs.LiveColumnVisible = false;
            Shots.Settle();
            Assert.Equal(1600, window.Slides.Bounds.Width);

            env.Prefs.SourcePanelVisible = true;
            env.Prefs.LiveColumnVisible = true;
            env.Prefs.ArrangementBarVisible = false;
            Shots.Settle();
            Assert.Equal(400, window.Sources.Bounds.Width);
            Assert.Equal(500, window.LiveColumn.Bounds.Width);
            Assert.False(Named<ListBox>(window.Slides, "SequenceList").IsEffectivelyVisible);
            window.Close();
        }
    }

    /// <summary>The picture of an output keeps 16:9 whatever the width of the Live column.</summary>
    [AvaloniaFact]
    public async Task Output_pictures_keep_their_shape_when_the_live_column_is_resized()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            env.Prefs.LiveColumnWidth = 480;
            Shots.Settle();
            OutputView first = window.LiveColumn.GetVisualDescendants().OfType<OutputView>().First();
            Assert.InRange(first.Bounds.Width, 460, 480);
            Assert.Equal(Math.Round(first.Bounds.Width * 9 / 16), first.Bounds.Height);
            window.Close();
        }
    }
}
