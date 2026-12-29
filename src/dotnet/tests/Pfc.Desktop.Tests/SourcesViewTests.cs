// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Desktop.Views;
using Pfc.Desktop.Views.Sources;
using Pfc.Domain;
using Pfc.Show;

namespace Pfc.Desktop.Tests;

/// <summary>
/// The source panel in a real (headless) window, driven the way an operator does: with the mouse only and with the keyboard
/// only (accept of work package UX2). Input goes through the window, so focus and hit testing are the real ones.
/// </summary>
public class SourcesViewTests
{
    private static T Named<T>(Control root, string name)
        where T : Control =>
        root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name)
        ?? throw new Xunit.Sdk.XunitException($"No {typeof(T).Name} named {name}");

    private static Point Centre(Visual control, MainWindow window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)
        ?? throw new Xunit.Sdk.XunitException("The control is not in the window");

    private static ListBoxItem Row(ListBox list, int index)
    {
        list.ScrollIntoView(index);
        Shots.Settle();
        return list.ContainerFromIndex(index) as ListBoxItem ?? throw new Xunit.Sdk.XunitException($"Row {index} of {list.Name} is not shown");
    }

    private static void Click(MainWindow window, Visual control, MouseButton button = MouseButton.Left, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Point at = Centre(control, window);
        window.MouseMove(at, modifiers);
        window.MouseDown(at, button, modifiers);
        window.MouseUp(at, button, modifiers);
        Shots.Settle();
    }

    private static void DoubleClick(MainWindow window, Visual control)
    {
        Point at = Centre(control, window);
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Shots.Settle();
    }

    private static void Drag(MainWindow window, Visual from, Point to)
    {
        Point start = Centre(from, window);
        window.MouseMove(start);
        window.MouseDown(start, MouseButton.Left);
        Shots.Settle();
        for (int step = 1; step <= 4; step++)
        {
            window.MouseMove(new Point(start.X + ((to.X - start.X) * step / 4), start.Y + ((to.Y - start.Y) * step / 4)), RawInputModifiers.LeftMouseButton);
            Shots.Settle();
        }
    }

    private static void Drop(MainWindow window, Point at)
    {
        window.MouseUp(at, MouseButton.Left);
        Shots.Settle();
    }

    private static void Key(MainWindow window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        Shots.Settle();
    }

    private static void Type(MainWindow window, string text)
    {
        window.KeyTextInput(text);
        Shots.Settle();
    }

    private static async Task UntilAsync(Func<bool> condition) => await TestEnv.WaitForAsync(() =>
    {
        Shots.Settle();
        return condition();
    });

    private static void ChooseMenuItem(MainWindow window, ContextMenu menu, System.Windows.Input.ICommand command)
    {
        Shots.Settle();
        Assert.True(menu.IsOpen, "The context menu did not open");
        MenuItem item = menu.Items.OfType<MenuItem>().Single(m => ReferenceEquals(m.Command, command));
        Assert.True(item.IsEffectivelyEnabled, "The menu item is disabled");
        if (ReferenceEquals(TopLevel.GetTopLevel(item), window))
        {
            Click(window, item);
        }
        else
        {
            // The menu is a window of its own in this environment: press the item there.
            item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
            Shots.Settle();
        }
    }

    private static object? Focused(MainWindow window) => window.FocusManager?.GetFocusedElement();

    private static bool FocusIsIn(MainWindow window, Control parent) =>
        Focused(window) is Visual v && (ReferenceEquals(v, parent) || parent.IsVisualAncestorOf(v));

    /// <summary>Accept of UX2: a service of six items can be built with the mouse only.</summary>
    [AvaloniaFact]
    public async Task A_service_of_six_items_is_built_with_the_mouse_only()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        try
        {
            await SourcesScreenshotTests.FillAsync(env);
            env.Picker.File = System.IO.Path.Combine(env.Dir, "invented-picture.png");
            await System.IO.File.WriteAllBytesAsync(env.Picker.File, [1, 2, 3]);
            MainViewModel vm = env.Main;
            SourcesView view = window.Sources;
            ListBox serviceSources = Named<ListBox>(view, "ServiceSourceList"), librarySources = Named<ListBox>(view, "LibrarySourceList");
            ListBox songs = Named<ListBox>(view, "SongList"), items = Named<ListBox>(view, "ServiceList");

            // + above the services: a new, empty service that is open and chosen, ready to be named.
            Click(window, Named<Button>(view, "NewServiceButton"));
            await UntilAsync(() => vm.ServicePanel.ServiceRows.Count == 4 && vm.Sources.Selected is { IsOpen: true, IsRenaming: true });
            SourceRowViewModel service = vm.Sources.Selected!;
            Assert.Empty(vm.ServicePanel.Items);
            await UntilAsync(() => Focused(window) is RenameBox);

            // A click elsewhere keeps the name; all songs become the contents.
            Click(window, Row(librarySources, 0));
            Assert.False(service.IsRenaming);
            await UntilAsync(() => vm.Sources.IsSongsChosen && songs.IsVisible && songs.ItemCount == 11);
            Assert.True(service.IsOpen);

            // 1: a double click adds a song.
            DoubleClick(window, Row(songs, 0));
            await UntilAsync(() => vm.ServicePanel.Items.Count == 1);

            // 2: dragging a song onto the service adds it; while it hovers, the service is marked.
            ListBoxItem target = Row(serviceSources, vm.ServicePanel.ServiceRows.IndexOf(service));
            Drag(window, Row(songs, 1), Centre(target, window));
            Assert.True(view.IsDragging);
            Assert.Contains("drop", target.Classes);
            Assert.True(Named<Border>(view, "DragBadge").IsVisible);
            Shots.Shot(window, "sources-drag-song-en");
            Drop(window, Centre(target, window));
            Assert.False(view.IsDragging);
            Assert.DoesNotContain("drop", target.Classes);
            await UntilAsync(() => vm.ServicePanel.Items.Count == 2);

            // 3 and 4: two songs selected with Ctrl, added from the context menu.
            Click(window, Row(songs, 3));
            Click(window, Row(songs, 5), MouseButton.Left, RawInputModifiers.Control);
            Assert.Equal(2, songs.SelectedItems!.Count);
            Click(window, Row(songs, 5), MouseButton.Right);
            Assert.Equal(2, songs.SelectedItems!.Count);
            ChooseMenuItem(window, songs.ContextMenu!, vm.Library.AddSongCommand);
            await UntilAsync(() => vm.ServicePanel.Items.Count == 4);

            // 5: two selected songs dragged together.
            Click(window, Row(songs, 7));
            Click(window, Row(songs, 8), MouseButton.Left, RawInputModifiers.Shift);
            // (Pressed on the other row of the two: a press on the row just clicked would count as a double click.)
            Drag(window, Row(songs, 7), Centre(target, window));
            Drop(window, Centre(target, window));
            await UntilAsync(() => vm.ServicePanel.Items.Count == 6);
            Assert.Equal(
                ["Evening Bells", "Harbour Song", "Market Day", "Open Door", "Placeholder Song Two", "Quiet Hills"],
                env.Show.State.Service!.Items.Select(i => i.Title));

            // A drop outside a service does nothing.
            Drag(window, Row(songs, 2), Centre(Row(librarySources, 1), window));
            Drop(window, Centre(Row(librarySources, 1), window));
            await Task.Delay(100);
            Shots.Settle();
            Assert.Equal(6, vm.ServicePanel.Items.Count);

            // Back to the service: its six items are the contents; the + adds a picture as the seventh.
            Click(window, target);
            Assert.True(vm.Sources.IsServiceChosen && items.IsVisible);
            Assert.Equal("6", Named<TextBlock>(view, "ContentsCount").Text);
            Button add = Named<Button>(view, "AddButton");
            Click(window, add);
            var flyout = (MenuFlyout)add.Flyout!;
            MenuItem picture = flyout.Items.OfType<MenuItem>().Single(m => ReferenceEquals(m.Command, vm.Library.AddImageCommand));
            picture.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            flyout.Hide();
            await UntilAsync(() => vm.ServicePanel.Items.Count == 7);

            // Reorder by dragging: the last row to the top, with a line where it will land.
            Drag(window, Row(items, 6), Centre(Row(items, 0), window) - new Vector(0, 8));
            Border line = Named<Border>(view, "DropLine");
            Assert.True(line.IsVisible);
            Shots.Shot(window, "sources-drag-reorder-en");
            Drop(window, Centre(Row(items, 0), window) - new Vector(0, 8));
            Assert.False(line.IsVisible);
            await UntilAsync(() => env.Show.State.Service!.Items[0].Kind == ServiceItemKind.Image);

            // Two rows together, dropped below the last row.
            Click(window, Row(items, 1));
            Click(window, Row(items, 2), MouseButton.Left, RawInputModifiers.Control);
            Drag(window, Row(items, 2), Centre(Row(items, 6), window) + new Vector(0, 9));
            Drop(window, Centre(Row(items, 6), window) + new Vector(0, 9));
            await UntilAsync(() => env.Show.State.Service!.Items[^1].Title == "Harbour Song");
            Assert.Equal(
                ["Market Day", "Open Door", "Placeholder Song Two", "Quiet Hills", "Evening Bells", "Harbour Song"],
                env.Show.State.Service!.Items.Skip(1).Select(i => i.Title));

            // Remove from the context menu: no question, and the bar with Undo puts it back.
            Click(window, Row(items, 0), MouseButton.Right);
            ChooseMenuItem(window, items.ContextMenu!, vm.ServicePanel.RemoveSelectedCommand);
            await UntilAsync(() => vm.ServicePanel.Items.Count == 6 && vm.ServicePanel.HasUndo);
            Assert.True(Named<Border>(view, "UndoBar").IsVisible);
            Shots.Shot(window, "sources-built-with-mouse-en");
            Click(window, Named<Button>(view, "UndoButton"));
            await UntilAsync(() => vm.ServicePanel.Items.Count == 7 && !vm.ServicePanel.HasUndo);
            Assert.Equal(ServiceItemKind.Image, env.Show.State.Service!.Items[0].Kind);
            Assert.False(Named<Border>(view, "UndoBar").IsVisible);

            // A right click on another service asks for its menu and does not open it.
            long open = vm.ServicePanel.OpenServiceId!.Value;
            SourceRowViewModel other = vm.ServicePanel.ServiceRows.First(r => r.ServiceId != open);
            Click(window, Row(serviceSources, vm.ServicePanel.ServiceRows.IndexOf(other)), MouseButton.Right);
            Assert.True(serviceSources.ContextMenu!.IsOpen, "The menu of the service opens");
            Assert.Same(other, vm.Sources.MenuService);
            serviceSources.ContextMenu.Close();
            await Task.Delay(100);
            Shots.Settle();
            Assert.Equal(open, vm.ServicePanel.OpenServiceId);
            Assert.Equal(open, vm.Sources.Selected!.ServiceId);
            Assert.Null(env.Show.State.Live);
        }
        finally
        {
            // Also after a failed assertion: a window that stays open keeps the test process from ending.
            window.Close();
        }
    }

    /// <summary>Accept of UX2: a service of six items can be built with the keyboard only.</summary>
    [AvaloniaFact]
    public async Task A_service_of_six_items_is_built_with_the_keyboard_only()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        try
        {
            await SourcesScreenshotTests.FillAsync(env);
            MainViewModel vm = env.Main;
            SourcesView view = window.Sources;
            ListBox serviceSources = Named<ListBox>(view, "ServiceSourceList"), librarySources = Named<ListBox>(view, "LibrarySourceList");
            ListBox songs = Named<ListBox>(view, "SongList"), items = Named<ListBox>(view, "ServiceList");
            TextBox filter = Named<TextBox>(view, "SearchBox");

            // Ctrl+N: a new service, with the cursor in its name. Type it, Enter.
            Key(window, PhysicalKey.N, RawInputModifiers.Control);
            await UntilAsync(() => Focused(window) is RenameBox);
            Type(window, "Evening service");
            Key(window, PhysicalKey.Enter);
            await UntilAsync(() => env.Show.State.Service!.Name == "Evening service");
            Assert.True(FocusIsIn(window, serviceSources), "After naming, the focus is back in the list of services");
            Assert.Equal(FocusKind.List, KeyMap.Classify(Focused(window)));

            // Ctrl+F: all songs, cursor in the filter. Type, Enter adds the first hit; arrow down, Enter adds the next.
            Key(window, PhysicalKey.F, RawInputModifiers.Control);
            await UntilAsync(() => filter.IsFocused && vm.Sources.IsSongsChosen);
            Type(window, "placeholder");
            await UntilAsync(() => songs.ItemCount == 2);
            Key(window, PhysicalKey.Enter);
            await UntilAsync(() => vm.ServicePanel.Items.Count == 1);
            Key(window, PhysicalKey.ArrowDown);
            Key(window, PhysicalKey.Enter);
            await UntilAsync(() => vm.ServicePanel.Items.Count == 2);
            Assert.True(filter.IsFocused);

            // Escape empties the filter and goes to the list; there the arrows move and Shift selects several.
            Key(window, PhysicalKey.Escape);
            await UntilAsync(() => songs.ItemCount == 11 && FocusIsIn(window, songs));
            Assert.Equal(0, songs.SelectedIndex);
            Key(window, PhysicalKey.ArrowDown);
            Key(window, PhysicalKey.ArrowDown);
            Assert.Equal(2, songs.SelectedIndex);
            Assert.Null(env.Show.State.SelectedItemId is { } sel && sel != env.Show.State.Service!.Items[^1].ItemId ? sel : null);
            Key(window, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
            Assert.Equal(2, songs.SelectedItems!.Count);
            Key(window, PhysicalKey.Enter);
            await UntilAsync(() => vm.ServicePanel.Items.Count == 4);
            Assert.Equal(["Placeholder Song One", "Placeholder Song Two", "Lantern Street", "Market Day"], env.Show.State.Service!.Items.Select(i => i.Title));

            // To the sources with Shift+Tab, down to Texts, Enter: the cursor is in the title of a new text item.
            for (int i = 0; i < 8 && !FocusIsIn(window, librarySources); i++)
            {
                Key(window, PhysicalKey.Tab, RawInputModifiers.Shift);
            }

            Assert.True(FocusIsIn(window, librarySources), "Shift+Tab reaches the library sources");
            int texts = vm.Library.Sources.IndexOf(vm.Library.Sources.First(s => s.Kind == SourceKind.Texts));
            for (int i = librarySources.SelectedIndex; i < texts; i++)
            {
                Key(window, PhysicalKey.ArrowDown);
            }

            Assert.True(vm.Sources.IsTextsChosen);
            Key(window, PhysicalKey.Enter);
            await UntilAsync(() => Named<TextBox>(view, "TextTitleBox").IsFocused);
            Type(window, "Welcome");
            Key(window, PhysicalKey.Tab);
            Type(window, "Welcome to the service");
            Key(window, PhysicalKey.Tab);
            Assert.True(Named<Button>(view, "AddTextButton").IsFocused);
            Key(window, PhysicalKey.Enter);
            await UntilAsync(() => vm.ServicePanel.Items.Count == 5);

            await UntilAsync(() => Named<TextBox>(view, "TextTitleBox").IsFocused);

            // Bible: the passage is looked up in the Bible workspace. Ctrl+3, type a reference, Enter looks it up, Tab to
            // "Add to service", Enter; Ctrl+1 goes back.
            Key(window, PhysicalKey.Digit3, RawInputModifiers.Control);
            await UntilAsync(() => vm.IsBibleWorkspace && Focused(window) is TextBox { Name: "ReferenceBox" });
            Type(window, "John 3:16-17");
            Key(window, PhysicalKey.Enter);
            await UntilAsync(() => vm.Bible.HasPassage);
            for (int i = 0; i < 12 && Focused(window) is not Button { Name: "AddButton" }; i++)
            {
                Key(window, PhysicalKey.Tab);
            }

            Assert.True(Focused(window) is Button { Name: "AddButton" }, "Tab reaches Add to service from the reference");
            Key(window, PhysicalKey.Enter);
            await UntilAsync(() => vm.ServicePanel.Items.Count == 6);
            Assert.Equal(
                [ServiceItemKind.Song, ServiceItemKind.Song, ServiceItemKind.Song, ServiceItemKind.Song, ServiceItemKind.TextSlides, ServiceItemKind.BiblePassage],
                env.Show.State.Service!.Items.Select(i => i.Kind));
            Key(window, PhysicalKey.Digit1, RawInputModifiers.Control);
            await UntilAsync(() => !vm.IsBibleWorkspace);
            Named<TextBox>(view, "TextTitleBox").Focus();

            // Back up through the sources: from the first library row the arrow goes on into the services.
            for (int i = 0; i < 8 && !FocusIsIn(window, librarySources); i++)
            {
                Key(window, PhysicalKey.Tab, RawInputModifiers.Shift);
            }

            Assert.True(FocusIsIn(window, librarySources), "Shift+Tab reaches the library sources after the Bible workspace");
            // The services are listed newest first, so the one made here is the top row; each row passed on the way is opened.
            for (int i = 0; i < 12 && !(vm.Sources.Selected is { Kind: SourceKind.Service, IsOpen: true, Title: "Evening service" }); i++)
            {
                Key(window, PhysicalKey.ArrowUp);
                await UntilAsync(() => vm.Sources.Selected is not { Kind: SourceKind.Service } s || s.ServiceId == vm.ServicePanel.OpenServiceId);
            }

            Assert.Equal("Evening service", vm.Sources.Selected!.Title);
            Assert.True(FocusIsIn(window, serviceSources));
            Assert.Equal("Evening service", env.Show.State.Service!.Name);

            // Enter goes into the items. Alt+arrows reorder, Delete removes, and Undo is one Tab away.
            Key(window, PhysicalKey.Enter);
            await UntilAsync(() => FocusIsIn(window, items));
            string last = env.Show.State.Service.Items[^1].ItemId;
            env.Show.Execute(new ItemSelect(last), CommandOrigin.Operator);
            await UntilAsync(() => items.SelectedIndex == 5);
            Key(window, PhysicalKey.Enter);
            Key(window, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            await UntilAsync(() => env.Show.State.Service!.Items[4].ItemId == last);
            Key(window, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            await UntilAsync(() => env.Show.State.Service!.Items[3].ItemId == last);
            Key(window, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
            await UntilAsync(() => env.Show.State.Service!.Items[4].ItemId == last);

            // Plain arrows in the items of the service go through the service, as everywhere in the window.
            Key(window, PhysicalKey.ArrowUp);
            await UntilAsync(() => items.SelectedIndex == 3);
            Key(window, PhysicalKey.Delete);
            await UntilAsync(() => vm.ServicePanel.Items.Count == 5 && vm.ServicePanel.HasUndo);
            Key(window, PhysicalKey.Tab);
            Assert.True(Named<Button>(view, "UndoButton").IsFocused, "Tab reaches Undo");
            Key(window, PhysicalKey.Enter);
            await UntilAsync(() => vm.ServicePanel.Items.Count == 6 && !vm.ServicePanel.HasUndo);
            Assert.Null(env.Show.State.Live);
        }
        finally
        {
            // Also after a failed assertion: a window that stays open keeps the test process from ending.
            window.Close();
        }
    }

    /// <summary>Whatever list of the panel has the focus, the paging keys page and F1 to F4 work; only up and down belong to a list of sources or songs.</summary>
    [AvaloniaFact]
    public async Task The_lists_of_the_panel_leave_the_live_keys_alone()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        try
        {
            await Shots.BuildDemoServiceAsync(env);
            await SourcesScreenshotTests.FillAsync(env);
            SourcesView view = window.Sources;
            ListBox librarySources = Named<ListBox>(view, "LibrarySourceList"), songs = Named<ListBox>(view, "SongList"), items = Named<ListBox>(view, "ServiceList");
            string song = env.Show.State.Live!.ItemId;
            Assert.Equal(1, env.Show.State.Live.Index);

            Click(window, Row(librarySources, 0));
            await UntilAsync(() => songs.IsVisible && songs.ItemCount == 11);
            Assert.Equal(FocusKind.List, KeyMap.Classify(Focused(window)));
            Assert.Equal(KeyCommand.None, KeyMap.Map(Avalonia.Input.Key.Down, KeyModifiers.None, FocusKind.List, false).Command);
            Assert.Equal(KeyCommand.Next, KeyMap.Map(Avalonia.Input.Key.Space, KeyModifiers.None, FocusKind.List, false).Command);
            Assert.Equal(KeyCommand.Previous, KeyMap.Map(Avalonia.Input.Key.Left, KeyModifiers.None, FocusKind.List, false).Command);
            Assert.Equal(KeyCommand.Blank, KeyMap.Map(Avalonia.Input.Key.F1, KeyModifiers.None, FocusKind.List, false).Command);
            Key(window, PhysicalKey.Space);
            Assert.Equal(2, env.Show.State.Live!.Index);

            Click(window, Row(songs, 4));
            Assert.True(FocusIsIn(window, songs));
            string selected = env.Show.State.SelectedItemId!;
            Key(window, PhysicalKey.ArrowDown);
            Assert.Equal(5, songs.SelectedIndex);
            Assert.Equal(selected, env.Show.State.SelectedItemId);
            Key(window, PhysicalKey.ArrowRight);
            Assert.Equal(3, env.Show.State.Live!.Index);
            Key(window, PhysicalKey.PageUp);
            Assert.Equal(2, env.Show.State.Live!.Index);
            Key(window, PhysicalKey.F1);
            Assert.True(env.Show.State.Blank);
            Key(window, PhysicalKey.F1);
            Assert.Equal(song, env.Show.State.Live!.ItemId);

            // In the items of the service the arrows walk through the service (not live), as before.
            env.Main.Sources.ShowOpenServiceCommand.Execute(null);
            Shots.Settle();
            Click(window, Row(items, 0));
            Assert.Equal(FocusKind.Other, KeyMap.Classify(Focused(window)));
            Key(window, PhysicalKey.ArrowDown);
            await UntilAsync(() => items.SelectedIndex == 1);
            Assert.Equal(env.Show.State.Service!.Items[1].ItemId, env.Show.State.SelectedItemId);
            Assert.Equal(2, env.Show.State.Live!.Index);
        }
        finally
        {
            // Also after a failed assertion: a window that stays open keeps the test process from ending.
            window.Close();
        }
    }

    /// <summary>Accept of UX2: a list of 10,000 songs scrolls smoothly. Only the rows in view exist, and a jump renders in a frame or two.</summary>
    [AvaloniaFact]
    public async Task Ten_thousand_songs_scroll_smoothly()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        try
        {
            var many = new List<Song>(10_000);
            for (int i = 0; i < 10_000; i++)
            {
                many.Add(TestEnv.MakeSong($"Invented song {i:00000}", "An invented line", i % 2 == 0 ? "Sample Songbook" : null, i % 2 == 0 ? i : null));
            }

            await env.Db.Songs.SaveManyAsync(many);
            ListBox songs = Named<ListBox>(window.Sources, "SongList");
            var shown = Stopwatch.StartNew();
            env.Main.Sources.Choose(env.Main.Library.Sources[0]);
            await env.Main.Library.SearchNowAsync(string.Empty);
            await UntilAsync(() => songs.ItemCount == 10_003);
            Shots.Settle();
            Assert.True(shown.ElapsedMilliseconds < 2000, $"Showing 10,000 songs took {shown.ElapsedMilliseconds} ms");
            int rows = songs.GetVisualDescendants().OfType<ListBoxItem>().Count();
            Assert.InRange(rows, 5, 60);

            // Jumps through the whole list and wheel steps: each one is laid out and drawn (in software here), and timed.
            Point over = Centre(songs, window);
            var times = new List<double>();
            foreach (int target in new[] { 500, 5000, 9999, 0, 7500, 2500 })
            {
                songs.ScrollIntoView(target);
                var watch = Stopwatch.StartNew();
                Shots.Settle();
                times.Add(watch.Elapsed.TotalMilliseconds);
                Assert.NotNull(songs.ContainerFromIndex(target));
            }

            for (int step = 0; step < 40; step++)
            {
                window.MouseWheel(over, new Vector(0, step < 20 ? -3 : 3));
                var watch = Stopwatch.StartNew();
                Shots.Settle();
                times.Add(watch.Elapsed.TotalMilliseconds);
            }

            times.Sort();
            double median = times[times.Count / 2];
            Assert.InRange(songs.GetVisualDescendants().OfType<ListBoxItem>().Count(), 5, 60);
            Assert.True(median < 50, $"A scroll step of the song list took {median:0.0} ms (median of {times.Count}, slowest {times[^1]:0.0} ms)");
            Shots.Shot(window, "sources-ten-thousand-songs-en");
        }
        finally
        {
            // Also after a failed assertion: a window that stays open keeps the test process from ending.
            window.Close();
        }
    }

    /// <summary>Typing in the filter of the window reaches the list at once, and typing never pages.</summary>
    [AvaloniaFact]
    public async Task The_filter_field_filters_while_typing_and_keeps_the_live_slide()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        try
        {
            await Shots.BuildDemoServiceAsync(env);
            await SourcesScreenshotTests.FillAsync(env);
            SourcesView view = window.Sources;
            ListBox items = Named<ListBox>(view, "ServiceList"), songs = Named<ListBox>(view, "SongList");
            TextBox filter = Named<TextBox>(view, "SearchBox");
            SlideRef live = env.Show.State.Live!;

            // The open service: its rows are hidden while they do not match.
            Click(window, filter);
            Type(window, "placeholder song");
            Assert.Equal("2 of 5", Named<TextBlock>(view, "ContentsCount").Text);
            Assert.Equal(2, items.GetVisualDescendants().OfType<ListBoxItem>().Count(r => r.IsVisible));
            Key(window, PhysicalKey.Space);
            Key(window, PhysicalKey.ArrowRight);
            Assert.Equal(live, env.Show.State.Live);
            Shots.Shot(window, "sources-service-filtered-en");

            // Ctrl+F: the whole library.
            Key(window, PhysicalKey.F, RawInputModifiers.Control);
            await UntilAsync(() => songs.IsVisible && songs.ItemCount == 11);
            Assert.Equal(string.Empty, filter.Text);
            Type(window, "lantern");
            await UntilAsync(() => songs.ItemCount == 1);
            Assert.Equal("1", Named<TextBlock>(view, "ContentsCount").Text);
            Assert.Equal(live, env.Show.State.Live);
        }
        finally
        {
            // Also after a failed assertion: a window that stays open keeps the test process from ending.
            window.Close();
        }
    }
}
