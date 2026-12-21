// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Pfc.Desktop.Controls;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Desktop.Views;
using Pfc.Desktop.Views.Live;
using Pfc.Show;

namespace Pfc.Desktop.Tests;

/// <summary>The Live column of work package UX4: layer rail, quick inputs, the picture with its tabs, and what the preview costs.</summary>
public class LiveColumnTests(ITestOutputHelper output)
{
    private static T Named<T>(Control root, string name)
        where T : Control =>
        root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name)
        ?? throw new Xunit.Sdk.XunitException($"No {typeof(T).Name} named {name} in {root.GetType().Name}");

    private static void Press(MainWindow window, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = window });
        Shots.Settle();
    }

    private static void PutEverythingOnScreen(TestEnv env)
    {
        env.Show.Execute(new LowerThirdShow("A. Speaker", "Guest"), CommandOrigin.Remote("phone"));
        env.Show.Execute(new AnnouncementShow(null, "Coffee after the service"), CommandOrigin.Remote("phone"));
        env.Show.Execute(new MessageShow("The car park closes at one"), CommandOrigin.Remote("phone"));
    }

    /// <summary>UX4 acceptance: every clear layer of the show module has its own button, shows its state and can be cleared on its own.</summary>
    [Theory]
    [InlineData(ClearLayer.Slide)]
    [InlineData(ClearLayer.LowerThird)]
    [InlineData(ClearLayer.Announcement)]
    [InlineData(ClearLayer.Message)]
    public async Task A_layer_shows_its_state_and_is_cleared_separately(ClearLayer layer)
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        MainViewModel main = env.Main;
        Assert.All(main.Layers, b => Assert.False(b.IsOn));

        env.Show.Execute(new SlideGoto(song, 0), CommandOrigin.Operator);
        PutEverythingOnScreen(env);
        Assert.All(main.Layers, b => Assert.True(b.IsOn));

        LayerButtonViewModel button = main.Layers.Single(b => b.Layer == layer);
        Assert.Contains(button.Name, button.Tip, StringComparison.Ordinal);
        button.ClearCommand.Execute(null);

        Assert.False(button.IsOn);
        Assert.False(LayerButtonViewModel.IsOnScreen(layer, env.Show.State));
        Assert.All(main.Layers.Where(b => b.Layer != layer), b => Assert.True(b.IsOn));
        Assert.Equal(CommandOrigin.Operator, env.Show.State.LastOrigin);
    }

    [Fact]
    public async Task The_rail_has_one_button_for_every_clear_layer_and_all_clears_the_rest()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        Assert.Equal(Enum.GetValues<ClearLayer>(), env.Main.Layers.Select(b => b.Layer));

        LayerButtonViewModel all = env.Main.Layers.Single(b => b.Layer == ClearLayer.All);
        Assert.False(all.IsOn);
        env.Show.Execute(new OutputLogo(true), CommandOrigin.Operator);
        Assert.True(all.IsOn);
        env.Show.Execute(new SlideGoto(song, 0), CommandOrigin.Operator);
        PutEverythingOnScreen(env);

        all.ClearCommand.Execute(null);
        Assert.All(env.Main.Layers, b => Assert.False(b.IsOn));
        Assert.Null(env.Show.State.Live);
        Assert.False(env.Show.State.Logo);
    }

    /// <summary>UX4 acceptance: Stage message, Name and role, Notice and Message, and no tab for timers, sound or macros.</summary>
    [Fact]
    public async Task The_quick_inputs_are_the_four_of_the_plan_and_nothing_else()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        Assert.Equal(
            [PromptKind.StageMessage, PromptKind.LowerThird, PromptKind.Announcement, PromptKind.Message],
            env.Main.Inputs.Select(i => i.Kind));
        Assert.Equal(["Stage message", "Name and role", "Notice", "Message"], env.Main.Inputs.Select(i => i.Title));
        Assert.Equal(4, Enum.GetValues<PromptKind>().Length);
        Assert.Same(env.Main.Inputs[0], env.Main.SelectedInput);
        Assert.Null(env.Main.Prompt);
    }

    [Fact]
    public async Task A_notice_and_a_message_are_shown_and_cleared_from_their_tabs()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        PromptViewModel notice = env.Main.Inputs.Single(i => i.Kind == PromptKind.Announcement);
        PromptViewModel message = env.Main.Inputs.Single(i => i.Kind == PromptKind.Message);

        Assert.False(notice.SubmitCommand.CanExecute(null));
        notice.Text = "  Coffee after the service ";
        notice.SubmitCommand.Execute(null);
        Assert.Equal(new AnnouncementContent(null, "Coffee after the service"), env.Show.State.Announcement);
        Assert.True(notice.IsOn);
        Assert.Contains("Coffee after the service", notice.StateText, StringComparison.Ordinal);
        Assert.False(message.IsOn);
        Assert.False(message.ClearOutputCommand.CanExecute(null));

        message.Text = "Doors open";
        message.SubmitCommand.Execute(null);
        Assert.Equal("Doors open", env.Show.State.Message);

        notice.ClearOutputCommand.Execute(null);
        Assert.Null(env.Show.State.Announcement);
        Assert.False(notice.IsOn);
        Assert.Equal(string.Empty, notice.Text);
        Assert.True(message.IsOn);
        message.ClearOutputCommand.Execute(null);
        Assert.Null(env.Show.State.Message);
    }

    [Fact]
    public async Task An_input_follows_what_somebody_else_put_on_screen()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        env.Show.Execute(new LowerThirdShow("B. Reader", "Elder"), CommandOrigin.Remote("phone"));
        PromptViewModel name = env.Main.Inputs.Single(i => i.Kind == PromptKind.LowerThird);
        Assert.True(name.IsOn);
        Assert.Equal(Loc.Format("Live.Input.OnScreen", "B. Reader · Elder"), name.StateText);

        env.Main.Handle(new KeyAction(KeyCommand.LowerThirdInput));
        Assert.Same(name, env.Main.SelectedInput);
        Assert.Same(name, env.Main.Prompt);
        Assert.Equal("B. Reader", name.Text);
        Assert.Equal("Elder", name.Subtitle);
    }

    /// <summary>The next name never goes out with the role of the previous one, however the first one left the screen.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_new_name_does_not_inherit_the_previous_role(bool clearedFromTheRail)
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        PromptViewModel name = env.Main.Inputs.Single(i => i.Kind == PromptKind.LowerThird);
        env.Main.Handle(new KeyAction(KeyCommand.LowerThirdInput));
        name.Text = "Person A";
        name.Subtitle = "Elder";
        name.SubmitCommand.Execute(null);
        if (clearedFromTheRail)
        {
            env.Main.Layers.Single(l => l.Layer == ClearLayer.LowerThird).ClearCommand.Execute(null);
        }
        else
        {
            name.ClearOutputCommand.Execute(null);
        }

        env.Main.Handle(new KeyAction(KeyCommand.LowerThirdInput));
        Assert.Equal(string.Empty, name.Subtitle);
        name.Text = "Person B";
        name.SubmitCommand.Execute(null);
        Assert.Equal(new LowerThirdContent("Person B", null), env.Show.State.LowerThird);

        // What somebody else put on screen replaces an old draft when the shortcut opens the tab.
        env.Show.Execute(new LowerThirdShow("Phone C", "Guest"), CommandOrigin.Remote("phone"));
        env.Main.Handle(new KeyAction(KeyCommand.LowerThirdInput));
        Assert.Equal(("Phone C", "Guest"), (name.Text, name.Subtitle));
    }

    /// <summary>Typing after a click on a tab, with the column hidden, or while the window changes size never reaches the live shortcuts.</summary>
    [AvaloniaFact]
    public async Task The_cursor_is_in_a_field_whenever_the_operator_may_type()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            TextBox text = Named<TextBox>(window.LiveColumn, "PromptText");
            object? Focused() => window.FocusManager?.GetFocusedElement();

            // A click on a tab.
            env.Main.SelectInputCommand.Execute(env.Main.Inputs[2]);
            Shots.Settle();
            Assert.Same(text, Focused());
            Assert.Same(env.Main.Inputs[2], env.Main.Prompt);
            Press(window, Key.Escape);

            // The column is hidden: the shortcut brings it back.
            env.Prefs.LiveColumnVisible = false;
            Shots.Settle();
            Press(window, Key.M, KeyModifiers.Control);
            Assert.True(env.Prefs.LiveColumnVisible);
            Assert.Same(text, Focused());

            // The window becomes narrow while typing: the strip takes the cursor over; and back.
            window.Width = 1000;
            Shots.Settle();
            Shots.Settle();
            Assert.True(env.Main.IsNarrow);
            Assert.Same(Named<TextBox>(window.LiveStrip, "PromptText"), Focused());
            Assert.NotNull(env.Main.Prompt);
            Assert.Equal(1, env.Show.State.Live!.Index);

            // Enter on an emptied field takes the stage message off.
            env.Show.Execute(new StageMessage("Wait"), CommandOrigin.Operator);
            Shots.Settle();
            TextBox strip = Named<TextBox>(window.LiveStrip, "PromptText");
            strip.Text = string.Empty;
            strip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = strip });
            Shots.Settle();
            Assert.Null(env.Show.State.StageMessage);
            Assert.Null(env.Main.Prompt);
            window.Close();
        }
    }

    /// <summary>The strip of the smallest window in German: the fields and buttons of the inputs do not overlap.</summary>
    [AvaloniaFact]
    public async Task The_inputs_of_the_strip_fit_in_the_smallest_window()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("de", 760, 520);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            Press(window, Key.L, KeyModifiers.Control);
            Shots.Shot(window, "live-strip-smallest-de");
            Grid row = Named<Grid>(window.LiveStrip, "InputRow");
            Control[] cells = [.. row.Children.Where(c => Grid.GetRow(c) == 1).OrderBy(c => c.Bounds.X)];
            Assert.Equal(4, cells.Length);
            for (int i = 1; i < cells.Length; i++)
            {
                Assert.True(cells[i].Bounds.X >= cells[i - 1].Bounds.Right, $"Cell {i} overlaps the one before it");
            }

            Assert.True(cells[1].Bounds.Width > 100, "Role: " + cells[1].Bounds.Width);
            Assert.True(row.Bounds.Right <= window.LiveStrip.Bounds.Width);
            window.Close();
        }
    }

    /// <summary>UX4: Ctrl+M and Ctrl+L open the right tab with the cursor in the field, Enter shows and Escape returns to the slides.</summary>
    [AvaloniaFact]
    public async Task Shortcuts_open_the_right_tab_with_the_cursor_and_escape_returns_to_the_slides()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            TextBox text = Named<TextBox>(window.LiveColumn, "PromptText");
            TextBox role = Named<TextBox>(window.LiveColumn, "PromptRole");
            Assert.Equal(1, env.Show.State.Live!.Index);

            Press(window, Key.L, KeyModifiers.Control);
            Assert.Equal(PromptKind.LowerThird, env.Main.SelectedInput!.Kind);
            Assert.True(text.IsFocused);
            Assert.True(role.IsVisible);

            // Typing never pages; Ctrl+M moves to the other tab and keeps the cursor in the field.
            Press(window, Key.Right);
            Press(window, Key.Space);
            Assert.Equal(1, env.Show.State.Live!.Index);
            Press(window, Key.M, KeyModifiers.Control);
            Assert.Equal(PromptKind.StageMessage, env.Main.SelectedInput!.Kind);
            Assert.True(text.IsFocused);
            Assert.False(role.IsVisible);

            // Enter shows and gives the keys back to the slides.
            text.Text = "Five minutes left";
            text.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = text });
            Shots.Settle();
            Assert.Equal("Five minutes left", env.Show.State.StageMessage);
            Assert.False(text.IsFocused);
            Assert.Null(env.Main.Prompt);
            Press(window, Key.Right);
            Assert.Equal(2, env.Show.State.Live!.Index);

            // A click in the field counts as well: Escape leaves it without changing anything on screen.
            text.Focus();
            Shots.Settle();
            Assert.Same(env.Main.SelectedInput, env.Main.Prompt);
            Press(window, Key.Escape);
            Assert.False(text.IsFocused);
            Assert.Null(env.Main.Prompt);
            Assert.Equal("Five minutes left", env.Show.State.StageMessage);
            Press(window, Key.Right);
            Assert.Equal(3, env.Show.State.Live!.Index);

            // F1 to F4 work while the cursor is in the field.
            Press(window, Key.M, KeyModifiers.Control);
            Press(window, Key.F1);
            Assert.True(env.Show.State.Blank);
            Press(window, Key.F2);
            Assert.True(env.Show.State.Logo);
            Press(window, Key.F3);
            Assert.Null(env.Show.State.Live);
            Press(window, Key.F4);
            Assert.False(env.Show.State.Logo);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task In_a_narrow_window_the_shortcut_opens_the_inputs_in_the_strip()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en", 1000, 700);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            Grid row = Named<Grid>(window.LiveStrip, "InputRow");
            Assert.False(row.IsVisible);

            Press(window, Key.L, KeyModifiers.Control);
            Assert.True(row.IsVisible);
            Assert.True(Named<TextBox>(window.LiveStrip, "PromptText").IsFocused);
            Press(window, Key.Escape);
            Assert.Null(env.Main.Prompt);
            Assert.False(Named<TextBox>(window.LiveStrip, "PromptText").IsFocused);

            // The rail is in the strip too.
            Assert.Equal(5, Named<LayerRailView>(window.LiveStrip, "Rail").GetVisualDescendants().OfType<Button>().Count());
            window.Close();
        }
    }

    /// <summary>One large picture with tabs; a double-click shows all three. Only what is on screen is copied from the preview ring.</summary>
    [AvaloniaFact]
    public async Task The_picture_follows_its_tab_and_only_pictures_on_screen_are_copied()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            LivePanelViewModel live = env.Main.Live;
            OutputView Shown() => window.LiveColumn.GetVisualDescendants().OfType<OutputView>().Single(v => v.IsEffectivelyVisible);
            Assert.Same(live.Views[0], Shown().Source);
            Assert.Equal([true, false, false], live.Views.Select(v => v.IsWatched));

            live.SelectCommand.Execute(live.Views[2]);
            Shots.Settle();
            Assert.Same(live.Views[2], Shown().Source);
            Assert.Equal([false, false, true], live.Views.Select(v => v.IsWatched));
            Assert.Equal([false, false, true], live.Views.Select(v => v.IsSelected));

            // One tick after the stage picture is chosen it is there.
            env.Host.PreviewSource.NewFrame();
            live.Tick();
            Assert.True(live.Views[2].HasSignal);

            Named<Border>(window.LiveColumn, "Pictures").RaiseEvent(new Avalonia.Input.TappedEventArgs(InputElement.DoubleTappedEvent, null!));
            Shots.Settle();
            Assert.True(live.ShowAll);
            Assert.All(live.Views, v => Assert.True(v.IsWatched));
            Assert.All(live.Views, v => Assert.False(v.IsSelected));
            Assert.Equal(3, window.LiveColumn.GetVisualDescendants().OfType<OutputView>().Count(v => v.IsEffectivelyVisible));

            live.SelectCommand.Execute(live.Views[1]);
            Shots.Settle();
            Assert.False(live.ShowAll);
            Assert.Equal([false, true, false], live.Views.Select(v => v.IsWatched));

            // With the column hidden nothing of it is copied.
            env.Prefs.LiveColumnVisible = false;
            Shots.Settle();
            Assert.All(live.Views, v => Assert.False(v.IsWatched));
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task No_signal_is_still_said_in_the_new_picture()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            env.Host.PreviewSource.Available = false;
            env.Main.Live.Tick();
            Assert.False(env.Main.Live.Selected.HasSignal);
            Avalonia.Media.Imaging.WriteableBitmap frame = Shots.Shot(window, "live-no-signal-en");
            OutputView picture = window.LiveColumn.GetVisualDescendants().OfType<OutputView>().Single(v => v.IsEffectivelyVisible);
            Assert.True(picture.Bounds.Width > 200, "The picture is large");

            // The words are drawn in the picture: the area is not one flat colour.
            Avalonia.Point origin = picture.TranslatePoint(default, window)!.Value;
            Assert.True(DistinctColours(frame, origin, picture.Bounds.Size) > 1, "\"No signal\" is drawn");

            // A hung engine dims the last picture and says the same.
            env.Host.PreviewSource.Available = true;
            env.Host.PreviewSource.NewFrame();
            env.Main.Live.Tick();
            env.Host.PreviewSource.Age = TimeSpan.FromSeconds(3);
            env.Main.Live.Tick();
            Assert.True(env.Main.Live.Selected.IsStale);
            Shots.Shot(window, "live-stale-en");
            window.Close();
        }
    }

    private static int DistinctColours(Avalonia.Media.Imaging.WriteableBitmap frame, Avalonia.Point origin, Avalonia.Size size)
    {
        var seen = new HashSet<int>();
        using Avalonia.Platform.ILockedFramebuffer fb = frame.Lock();
        double scale = fb.Size.Width / frame.Size.Width;
        int x0 = (int)(origin.X * scale), y0 = (int)(origin.Y * scale), w = (int)(size.Width * scale), h = (int)(size.Height * scale);
        for (int y = y0 + 2; y < y0 + h - 2 && y < fb.Size.Height; y++)
        {
            for (int x = x0 + 2; x < x0 + w - 2 && x < fb.Size.Width; x++)
            {
                seen.Add(System.Runtime.InteropServices.Marshal.ReadInt32(fb.Address, (y * fb.RowBytes) + (x * 4)));
            }
        }

        return seen.Count;
    }

    /// <summary>
    /// UX4 acceptance: the preview costs no more CPU than in 0.1. Version 0.1 copied all three outputs on every tick (here: the
    /// same view model with nothing hidden); the new column copies the one that is shown. Asserted is the number of copies;
    /// the time per tick is written to the test output for the report. Drawing is not measured: one picture is drawn instead of three.
    /// </summary>
    [AvaloniaFact]
    public void The_preview_costs_no_more_than_in_version_0_1()
    {
        const int ticks = 300;
        var source = new CountingPreviewSource();

        // Version 0.1: three pictures, all copied on every tick.
        var old = new LivePanelViewModel(source, TimeProvider.System);
        long oldTime = Measure(old, source, ticks);
        int oldCopies = source.Copies;

        // Now: the chosen picture is on screen, the other two are not.
        source.Copies = 0;
        var live = new LivePanelViewModel(source, TimeProvider.System);
        var pictures = new StackPanel();
        foreach (OutputViewViewModel view in live.Views)
        {
            pictures.Children.Add(new OutputView { Source = view, IsVisible = ReferenceEquals(view, live.Selected) });
        }

        var window = new Window { Width = 400, Height = 300, Content = pictures };
        window.Show();
        Shots.Settle();
        long newTime = Measure(live, source, ticks);
        int newCopies = source.Copies;
        window.Close();

        output.WriteLine($"0.1 layout: {oldCopies} frame copies, {oldTime * 1000.0 / Stopwatch.Frequency / ticks:F3} ms per tick");
        output.WriteLine($"new layout: {newCopies} frame copies, {newTime * 1000.0 / Stopwatch.Frequency / ticks:F3} ms per tick");
        Assert.Equal(ticks * 3, oldCopies);
        Assert.Equal(ticks, newCopies);
    }

    private static long Measure(LivePanelViewModel live, CountingPreviewSource source, int ticks)
    {
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < ticks; i++)
        {
            source.NewFrame();
            live.Tick();
        }

        return Stopwatch.GetTimestamp() - start;
    }

    /// <summary>A preview source with pictures of 480 × 270 that counts how often a frame is copied.</summary>
    private sealed class CountingPreviewSource : IPreviewSource
    {
        private const int W = 480, H = 270;
        private readonly byte[] _frame = new byte[W * H * 4];
        private long _id = 1;

        public int Copies { get; set; }

        public void NewFrame() => _id++;

        public bool TryGetSize(PreviewProfile profile, out int width, out int height)
        {
            width = W;
            height = H;
            return true;
        }

        public bool TryCopyNewest(PreviewProfile profile, long afterFrameId, Span<byte> destination, out PreviewFrameInfo info)
        {
            info = default;
            if (_id == afterFrameId || destination.Length < _frame.Length)
            {
                return false;
            }

            _frame.CopyTo(destination);
            Copies++;
            info = new PreviewFrameInfo(W, H, W * 4, _id, profile == PreviewProfile.Stream);
            return true;
        }
    }
}
