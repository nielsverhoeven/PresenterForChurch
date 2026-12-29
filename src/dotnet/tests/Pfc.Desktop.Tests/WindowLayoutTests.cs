// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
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

            // Sources: the source list (services and library), the items of the open service, the songs, the filter, and every
            // action of 0.1 on a button or in a context menu.
            Assert.Same(vm.ServicePanel.ServiceRows, Named<ListBox>(window.Sources, "ServiceSourceList").ItemsSource);
            Assert.Same(vm.Library.Sources, Named<ListBox>(window.Sources, "LibrarySourceList").ItemsSource);
            Assert.Same(vm.ServicePanel.Items, Named<ListBox>(window.Sources, "ServiceList").ItemsSource);
            Assert.NotNull(Named<TextBox>(window.Sources, "SearchBox"));
            Assert.Same(vm.Library.Songs, Named<ListBox>(window.Sources, "SongList").ItemsSource);
            var sourceCommands = new List<System.Windows.Input.ICommand?>();
            foreach (SourceRowViewModel source in vm.Library.Sources.Reverse().Append(vm.Sources.SelectedService!))
            {
                // Texts, pictures and Bible are "add" actions: their fields show when that source is chosen.
                vm.Sources.Choose(source);
                Shots.Settle();
                sourceCommands.AddRange(window.Sources.GetVisualDescendants().OfType<Button>().Select(b => b.Command));
            }

            foreach (ListBox list in window.Sources.GetVisualDescendants().OfType<ListBox>().Where(l => l.ContextMenu is not null))
            {
                // The items of a context menu get their commands when the menu opens.
                list.ContextMenu!.Open(list);
                Shots.Settle();
                sourceCommands.AddRange(list.ContextMenu.Items.OfType<MenuItem>().Select(m => m.Command));
                list.ContextMenu.Close();
                Shots.Settle();
            }

            (string Name, System.Windows.Input.ICommand Command)[] expected =
            [
                ("new service", vm.ServicePanel.NewServiceCommand), ("rename service", vm.ServicePanel.BeginRenameServiceCommand),
                ("delete service", vm.ServicePanel.DeleteServiceRowCommand), ("move up", vm.ServicePanel.MoveUpCommand),
                ("move down", vm.ServicePanel.MoveDownCommand), ("remove", vm.ServicePanel.RemoveSelectedCommand),
                ("add song", vm.Library.AddSongCommand), ("edit song", vm.Library.EditSongCommand), ("new song", vm.Library.NewSongCommand),
                ("add text", vm.Library.AddTextCommand), ("add picture", vm.Library.AddImageCommand),
            ];
            Assert.Empty(expected.Where(e => !sourceCommands.Any(c => ReferenceEquals(c, e.Command))).Select(e => e.Name));

            // Slides: one tile per slide, the size, edit song, the arrangement bar (its menus and gestures: SlidesViewTests).
            Assert.Equal(6, window.Slides.GetVisualDescendants().OfType<SlideThumbnail>().Count());
            Assert.Equal(UiPreferences.TileWidthMedium, Named<Slider>(window.Slides, "TileSize").Value);
            Assert.Same(vm.Grid.Arrangement!.Sequence, Named<ListBox>(window.Slides, "SequenceList").ItemsSource);
            Button[] slideButtons = [.. window.Slides.GetVisualDescendants().OfType<Button>()];
            Assert.Contains(slideButtons, b => ReferenceEquals(b.Command, vm.EditSelectedSongCommand));
            Assert.NotNull(Named<Button>(window.Slides, "ArrangementPicker").Flyout);
            Assert.NotNull(Named<Button>(window.Slides, "AddButton").Flyout);
            Assert.NotNull(Named<Button>(window.Slides, "SaveButton").Flyout);

            // Live: the three outputs and the four output buttons, next to the picture they change.
            Assert.Equal(3, window.LiveColumn.GetVisualDescendants().OfType<OutputView>().Count());
            Button[] liveButtons = [.. window.LiveColumn.GetVisualDescendants().OfType<Button>()];
            Assert.Contains(liveButtons, b => ReferenceEquals(b.Command, vm.BlankCommand));
            Assert.Contains(liveButtons, b => ReferenceEquals(b.Command, vm.LogoCommand));
            Assert.Contains(liveButtons, b => ReferenceEquals(b.Command, vm.ClearTextCommand));
            Assert.Contains(liveButtons, b => ReferenceEquals(b.Command, vm.ClearAllCommand));

            // Shell: search, themes and the outputs are in the tool bar, every screen is in the menu, the status bar opens the details.
            Button[] tools = [.. window.Toolbar.GetVisualDescendants().OfType<Button>()];
            Assert.Contains(tools, b => ReferenceEquals(b.Command, vm.SearchCommand));
            Assert.NotNull(Named<Button>(window.Toolbar, "ThemesButton"));
            foreach (string tool in new[] { "AudienceTool", "StreamTool", "StageTool" })
            {
                Assert.NotNull(Named<Button>(Named<Pfc.Desktop.Views.Shell.OutputToolView>(window.Toolbar, tool), "ToolButton").Flyout);
            }

            Assert.NotNull(Named<Button>(window.Toolbar, "PhonesButton").Flyout);
            MenuItem[] menus = [.. window.MenuBar.GetVisualDescendants().OfType<Menu>().Single().Items.OfType<MenuItem>()];
            MenuItem[] items = [.. menus.SelectMany(m => m.Items.OfType<MenuItem>())];
            Assert.Equal(6, menus.Length);
            Assert.Contains(items, i => ReferenceEquals(i.Command, vm.OpenSettingsCommand));
            Assert.Contains(items, i => ReferenceEquals(i.Command, vm.OpenOutputsCommand));
            Assert.Contains(items, i => ReferenceEquals(i.Command, vm.OpenRemoteCommand));
            Assert.Contains(items, i => ReferenceEquals(i.Command, vm.OpenThemesCommand));
            Assert.Contains(items, i => ReferenceEquals(i.Command, vm.ExitCommand));
            // Nothing dead: every menu item has a command or opens a submenu, every tool bar button has a command or opens something.
            Assert.All(items, i => Assert.True(i.Command is not null || i.ItemsSource is not null || i.Items.Count > 0));
            Assert.All(tools, b => Assert.True(b.Command is not null || b.Flyout is not null || b.Name == "ThemesButton"));
            Button[] status = [.. window.StatusBar.GetVisualDescendants().OfType<Button>()];
            // Three outputs, restart, NDI, AI tools (hidden until allowed), phones, licence.
            Assert.Equal(8, status.Length);
            Assert.False(status.Single(b => ReferenceEquals(b.Command, vm.OpenAiToolsCommand)).IsVisible);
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
                await env.WaitForUiAsync(() =>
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

            // Ctrl+M opens the stage message tab of the Live column with the cursor in it; Escape gives the keys back.
            Press(window, Key.M, KeyModifiers.Control);
            Assert.NotNull(env.Main.Prompt);
            Assert.True(Named<TextBox>(window.LiveColumn, "PromptText").IsFocused);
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

    /// <summary>Widths stored on a large screen never squeeze the slides away or push the Live column out of a smaller window.</summary>
    [AvaloniaTheory]
    [InlineData(1200, 900)]
    [InlineData(1600, 900)]
    [InlineData(760, 520)]
    public async Task The_slides_keep_their_room_whatever_the_stored_panel_widths(int width, int height)
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en", width, height);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            env.Prefs.SourcePanelWidth = UiPreferences.MaxPanelWidth;
            env.Prefs.LiveColumnWidth = UiPreferences.MaxPanelWidth;
            Shots.Settle();
            Assert.True(window.Slides.Bounds.Width >= 320, "Slides: " + window.Slides.Bounds.Width);
            Assert.True(window.Sources.Bounds.Width >= UiPreferences.MinPanelWidth);
            double used = window.Sources.Bounds.Width + window.Slides.Bounds.Width + (window.LiveColumn.IsVisible ? window.LiveColumn.Bounds.Width : 0);
            Assert.True(used <= width, $"{used} of {width}");
            // The preference itself is kept for the day the window is large again.
            Assert.Equal(UiPreferences.MaxPanelWidth, env.Prefs.SourcePanelWidth);
            Assert.Equal(UiPreferences.MaxPanelWidth, env.Prefs.LiveColumnWidth);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task A_long_title_is_cut_off_and_leaves_the_buttons_in_the_strip()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en", 1200, 800);
        await using (env)
        {
            await env.Main.Workspace.AddItemAsync(new Pfc.Domain.TextSlidesItem(string.Join(' ', Enumerable.Repeat("A very long invented title", 12)), ["One slide"]));
            env.Show.Execute(new ItemSelect(env.Show.State.Service!.Items[0].ItemId), CommandOrigin.Operator);
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return env.Main.Grid.Tiles.Count == 1;
            });
            Slider large = Named<Slider>(window.Slides, "TileSize");
            Avalonia.Point? translated = large.TranslatePoint(new Avalonia.Point(large.Bounds.Width, 0), window.Slides);
            Assert.True(translated.HasValue, "The size buttons are not inside the slide area");
            Avalonia.Point right = translated.GetValueOrDefault();
            Assert.True(right.X <= window.Slides.Bounds.Width, $"The size buttons end at {right.X} in a strip of {window.Slides.Bounds.Width}");
            window.Close();
        }
    }

    /// <summary>After the menu bar was used and closed again, the paging keys work at once; while it is open they belong to the menu.</summary>
    [AvaloniaFact]
    public async Task A_menu_that_is_closed_again_gives_the_paging_keys_back()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            Menu menu = window.MenuBar.GetVisualDescendants().OfType<Menu>().Single();
            MenuItem outputs = menu.Items.OfType<MenuItem>().ElementAt(1);
            outputs.Focus();
            menu.Open();
            outputs.Open();
            Shots.Settle();
            Assert.True(menu.IsOpen);
            Assert.Equal(FocusKind.TextInput, KeyMap.Classify(outputs));
            Assert.Equal(FocusKind.TextInput, KeyMap.Classify(outputs.Items.OfType<MenuItem>().First()));
            Press(window, Key.Space);
            Assert.Equal(1, env.Show.State.Live!.Index);

            menu.Close();
            Shots.Settle();
            Assert.False(menu.IsOpen);
            outputs.Focus();
            Shots.Settle();
            Assert.Equal(FocusKind.Other, KeyMap.Classify(window.FocusManager?.GetFocusedElement()));
            Press(window, Key.Space);
            Assert.Equal(2, env.Show.State.Live!.Index);
            Press(window, Key.PageDown);
            Assert.Equal(3, env.Show.State.Live!.Index);
            window.Close();
        }
    }

    /// <summary>A held key repeats paging, but makes one service and opens one window.</summary>
    [AvaloniaFact]
    public async Task A_held_shortcut_that_creates_something_acts_once()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            int services = env.Main.ServicePanel.Services.Count;
            for (int i = 0; i < 5; i++)
            {
                Press(window, Key.N, KeyModifiers.Control);
            }

            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return env.Main.ServicePanel.Services.Count > services;
            });
            await Task.Delay(200);
            Shots.Settle();
            Assert.Equal(services + 1, env.Main.ServicePanel.Services.Count);

            // Releasing the key arms it again.
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.N, KeyModifiers = KeyModifiers.Control, Source = window });
            Press(window, Key.N, KeyModifiers.Control);
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return env.Main.ServicePanel.Services.Count == services + 2;
            });
            window.Close();
        }
    }

    /// <summary>At the smallest window the strip shows the audience picture only, so that the live and next text stay readable.</summary>
    [AvaloniaFact]
    public async Task The_strip_keeps_room_for_the_live_text_in_the_smallest_window()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en", 760, 520);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            Shots.Shot(window, "main-smallest-en");
            Assert.Single(window.LiveStrip.GetVisualDescendants().OfType<OutputView>(), v => v.IsEffectivelyVisible);
            TextBlock live = window.LiveStrip.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == env.Main.Live.LiveText);
            Assert.True(live.Bounds.Width > 150, "Live text: " + live.Bounds.Width);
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
            Assert.InRange(first.Bounds.Width, 400, 480); // the layer rail stands beside it
            Assert.Equal(Math.Round(first.Bounds.Width * 9 / 16), first.Bounds.Height);
            window.Close();
        }
    }
}
