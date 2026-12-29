// SPDX-License-Identifier: GPL-3.0-only
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Desktop.Views;
using Pfc.Show;

namespace Pfc.Desktop.Tests;

/// <summary>
/// The menu bar, the tool bar and the status bar (work package UX1 of <c>design/07-ui-refresh.md</c>): every item works or says
/// why not, the menu is operated with the keyboard alone, an open menu keeps the paging keys, and the menu, the tool bar and the
/// shortcuts share their command objects.
/// </summary>
public class ShellTests
{
    private static Menu Bar(MainWindow window) => window.MenuBar.GetVisualDescendants().OfType<Menu>().Single();

    private static IEnumerable<MenuItem> Leaves(ItemsControl parent) =>
        parent.Items.OfType<MenuItem>().SelectMany(i => i.Items.Count > 0 && i.ItemsSource is null ? Leaves(i) : [i]);

    private static MenuItem Item(MainWindow window, string key) =>
        Leaves(Bar(window)).Concat(Bar(window).Items.OfType<MenuItem>()).Concat(Bar(window).Items.OfType<MenuItem>().SelectMany(m => m.Items.OfType<MenuItem>()))
            .First(i => (string?)i.Header == Loc.Get(key));

    private static void Key(MainWindow window, Key key, PhysicalKey physical, string? symbol = null, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, symbol);
        window.KeyRelease(key, RawInputModifiers.None, physical, symbol);
        Shots.Settle();
    }

    private static Button Named(Control root, string name) =>
        (TopLevel.GetTopLevel(root) as Control ?? root).GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == name)
        ?? Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(root)!).OfType<Button>().First(b => b.Name == name);

    private static void Click(MainWindow window, Button button)
    {
        Point centre = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
        Shots.Settle();
    }

    private static Button Tool(MainWindow window, string name) =>
        window.Toolbar.GetVisualDescendants().OfType<Pfc.Desktop.Views.Shell.OutputToolView>().Single(v => v.Name == name).GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ToolButton");

    private static void ChooseProjector(TestEnv env)
    {
        MonitorInfo projector = env.Host.OutputHost.Monitors[1];
        env.Prefs.Audience.MonitorId = projector.Id;
        env.Prefs.Audience.MonitorRect = projector.Rect;
    }

    /// <summary>Accept: every item in the table works or is disabled with a reason.</summary>
    [AvaloniaFact]
    public async Task Every_menu_item_has_a_command_and_a_disabled_item_says_why()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            Menu bar = Bar(window);
            Assert.Equal(
                ["Shell.Menu.File", "Shell.Menu.Edit", "Shell.Menu.Live", "Shell.Menu.Outputs", "Shell.Menu.View", "Shell.Menu.Help"],
                bar.Items.OfType<MenuItem>().Select(m => Loc.TableNames.Count > 0 ? KeyOf((string)m.Header!) : null));

            void Check()
            {
                Shots.Settle();
                foreach (MenuItem item in Leaves(bar))
                {
                    string name = (string)item.Header!;
                    Assert.True(item.Command is not null || item.ItemsSource is not null, name + " does nothing");
                    if (!item.IsEnabled)
                    {
                        Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(item) as string), name + " is disabled without a reason");
                        Assert.True(ToolTip.GetShowOnDisabled(item), name + " hides its reason while disabled");
                    }
                    else if (item.ItemsSource is null)
                    {
                        Assert.True(item.Command!.CanExecute(item.CommandParameter), name + " is enabled but its command refuses");
                    }
                }
            }

            // A song is selected, direct live: only Take is off.
            Check();
            Assert.False(Item(window, "Shell.Menu.Take").IsEnabled);
            Assert.Equal(Loc.Get("Shell.Why.NoPreviewMode"), ToolTip.GetTip(Item(window, "Shell.Menu.Take")));
            Assert.True(Item(window, "Shell.Menu.EditSong").IsEnabled);
            Assert.True(Item(window, "Shell.Menu.Arrangement").IsEnabled);

            // A text item is selected: no song to edit, no arrangement to choose.
            env.Show.Execute(new ItemSelect(env.Show.State.Service!.Items[0].ItemId), CommandOrigin.Operator);
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return env.Main.Grid.Arrangement is null;
            });
            Check();
            Assert.False(Item(window, "Shell.Menu.EditSong").IsEnabled);
            Assert.Equal(Loc.Get("Shell.Why.NoSong"), ToolTip.GetTip(Item(window, "Shell.Menu.EditSong")));
            Assert.False(Item(window, "Shell.Menu.Arrangement").IsEnabled);

            // Preview mode on: Take works. The slides at their largest: "Larger" is off and says so.
            env.Main.TogglePreviewModeCommand.Execute(null);
            env.Prefs.TileWidth = UiPreferences.MaxTileWidth;
            Check();
            Assert.True(Item(window, "Shell.Menu.Take").IsEnabled);
            Assert.False(Item(window, "Shell.Menu.LargerSlides").IsEnabled);

            // Items only disappear by design: a workspace that is not built yet.
            Assert.Equal(env.Main.EditWorkspace.IsAvailable, Item(window, "Shell.Menu.WorkspaceEdit").IsVisible);
            Assert.Equal(env.Main.BibleWorkspace.IsAvailable, Item(window, "Shell.Menu.WorkspaceBible").IsVisible);
            Assert.All(Leaves(bar).Where(i => (string?)i.Header != Loc.Get("Shell.Menu.WorkspaceEdit") && (string?)i.Header != Loc.Get("Shell.Menu.WorkspaceBible")), i => Assert.True(i.IsVisible));
            window.Close();
        }
    }

    private static string? KeyOf(string header) =>
        Loc.Table("Areas.Shell", "en").FirstOrDefault(p => p.Key.StartsWith("Shell.Menu.", StringComparison.Ordinal) && p.Value == header).Key;

    /// <summary>Accept: the commands behind menu, tool bar and shortcut are the same objects.</summary>
    [AvaloniaFact]
    public async Task Menu_tool_bar_and_shortcut_share_one_command_object()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            MainViewModel vm = env.Main;
            MenuItem[] items = [.. Leaves(Bar(window))];

            // Every key the menu shows is the key of the key map, and that key runs the very command of the menu item.
            var shown = new HashSet<KeyCommand>();
            var listKeys = new List<string>();
            foreach (MenuItem item in items.Where(i => i.InputGesture is not null))
            {
                KeyGesture gesture = item.InputGesture!;
                KeyAction action = KeyMap.Map(gesture.Key, gesture.KeyModifiers, FocusKind.Other, previewMode: true);
                if (action.Command == KeyCommand.None)
                {
                    listKeys.Add(gesture.ToString());
                    continue;
                }

                (ICommand command, object? parameter) = vm.CommandFor(action.Command)!.Value;
                Assert.Same(item.Command, command);
                Assert.Equal(item.CommandParameter, parameter);
                shown.Add(action.Command);
            }

            // Three keys belong to the service list, which handles them while it has the focus, with the same commands.
            Assert.Equal(["Alt+Up", "Alt+Down", "Delete"], listKeys);
            Assert.Same(vm.ServicePanel.MoveUpCommand, Item(window, "Shell.Menu.MoveUp").Command);
            Assert.Same(vm.ServicePanel.MoveDownCommand, Item(window, "Shell.Menu.MoveDown").Command);
            Assert.Same(vm.ServicePanel.RemoveSelectedCommand, Item(window, "Shell.Menu.RemoveItem").Command);

            // Every shortcut of the key map is in the menu, except the jump to a section, which carries the section in its key.
            Assert.Equal(Enum.GetValues<KeyCommand>().Where(k => k is not (KeyCommand.None or KeyCommand.JumpSection)).Order(), shown.Order());
            Assert.Null(vm.CommandFor(KeyCommand.JumpSection));

            // The tool bar and the status bar use the commands of the menu.
            Button[] tools = [.. window.Toolbar.GetVisualDescendants().OfType<Button>()];
            Assert.Contains(tools, b => ReferenceEquals(b.Command, Item(window, "Shell.Menu.Search").Command));
            Assert.Equal(3, tools.Count(b => ReferenceEquals(b.Command, Item(window, "Shell.Menu.WorkspaceShow").Command)));
            Button[] status = [.. window.StatusBar.GetVisualDescendants().OfType<Button>()];
            Assert.Contains(status, b => ReferenceEquals(b.Command, Item(window, "Shell.Menu.RestartEngine").Command));
            Assert.Contains(status, b => ReferenceEquals(b.Command, Item(window, "Shell.Menu.Phones").Command));
            Assert.Contains(status, b => ReferenceEquals(b.Command, Item(window, "Shell.Menu.OutputSettings").Command));
            Assert.Same(vm.AudienceOutput.ToggleScreenCommand, Item(window, "Shell.Menu.AudienceScreen").Command);

            // And a pressed key really goes through that command.
            vm.Handle(new KeyAction(KeyCommand.Blank));
            Assert.True(env.Show.State.Blank);
            vm.Handle(new KeyAction(KeyCommand.NextItem));
            Assert.Equal(env.Show.State.Service!.Items[2].ItemId, env.Show.State.SelectedItemId);
            vm.Handle(new KeyAction(KeyCommand.LowerThirdInput));
            Assert.NotNull(vm.Prompt);
            window.Close();
        }
    }

    /// <summary>Accept: the menu can be operated with the keyboard alone.</summary>
    [AvaloniaFact]
    public async Task The_menu_is_operated_with_the_keyboard_alone()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            Menu bar = Bar(window);
            MenuItem view = bar.Items.OfType<MenuItem>().ElementAt(4);

            // Alt opens the bar, V opens View, C chooses "Live column": the column goes.
            Key(window, Avalonia.Input.Key.LeftAlt, PhysicalKey.AltLeft, modifiers: RawInputModifiers.Alt);
            Assert.True(bar.IsOpen);
            Key(window, Avalonia.Input.Key.V, PhysicalKey.V, "v");
            Assert.True(view.IsSubMenuOpen);
            Assert.True(env.Prefs.LiveColumnVisible);
            Key(window, Avalonia.Input.Key.C, PhysicalKey.C, "c");
            Assert.False(env.Prefs.LiveColumnVisible);
            Assert.False(bar.IsOpen);

            // Alt, arrows and Enter: right to Edit, down to "Search", Enter puts the cursor in the search field.
            Key(window, Avalonia.Input.Key.LeftAlt, PhysicalKey.AltLeft, modifiers: RawInputModifiers.Alt);
            Key(window, Avalonia.Input.Key.Right, PhysicalKey.ArrowRight);
            Key(window, Avalonia.Input.Key.Down, PhysicalKey.ArrowDown);
            MenuItem edit = bar.Items.OfType<MenuItem>().ElementAt(1);
            Assert.True(edit.IsSubMenuOpen);
            Assert.True(edit.Items.OfType<MenuItem>().First().IsSelected);
            Key(window, Avalonia.Input.Key.Enter, PhysicalKey.Enter);
            Assert.False(bar.IsOpen);
            Assert.IsType<TextBox>(window.FocusManager?.GetFocusedElement());

            // Escape leaves the menu without doing anything.
            Key(window, Avalonia.Input.Key.LeftAlt, PhysicalKey.AltLeft, modifiers: RawInputModifiers.Alt);
            Key(window, Avalonia.Input.Key.F, PhysicalKey.F, "f");
            Assert.True(bar.Items.OfType<MenuItem>().First().IsSubMenuOpen);
            Key(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
            Key(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
            Assert.False(bar.IsOpen);
            Assert.Null(env.Main.ErrorMessage);
            window.Close();
        }
    }

    /// <summary>Accept: an open menu never lets Space or an arrow page the live slide; F1 to F4 still work.</summary>
    [AvaloniaFact]
    public async Task An_open_menu_keeps_space_and_the_arrows_and_F1_to_F4_still_work()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            Menu bar = Bar(window);
            ShowState before = env.Show.State;
            Assert.Equal(1, before.Live!.Index);

            // The bar alone (Alt), then a menu, then a submenu: the paging keys stay in the menu at every depth.
            Key(window, Avalonia.Input.Key.LeftAlt, PhysicalKey.AltLeft, modifiers: RawInputModifiers.Alt);
            Assert.True(bar.IsOpen);
            Key(window, Avalonia.Input.Key.Right, PhysicalKey.ArrowRight);
            Key(window, Avalonia.Input.Key.Left, PhysicalKey.ArrowLeft);
            Key(window, Avalonia.Input.Key.F, PhysicalKey.F, "f");
            foreach ((Key key, PhysicalKey physical) in new[]
                     {
                         (Avalonia.Input.Key.Down, PhysicalKey.ArrowDown), (Avalonia.Input.Key.Down, PhysicalKey.ArrowDown), (Avalonia.Input.Key.Up, PhysicalKey.ArrowUp),
                         (Avalonia.Input.Key.PageDown, PhysicalKey.PageDown), (Avalonia.Input.Key.PageUp, PhysicalKey.PageUp),
                         (Avalonia.Input.Key.R, PhysicalKey.R), (Avalonia.Input.Key.D2, PhysicalKey.Digit2),
                     })
            {
                Key(window, key, physical);
                Assert.Equal(before.Live, env.Show.State.Live);
                Assert.Equal(before.SelectedItemId, env.Show.State.SelectedItemId);
            }

            Assert.True(bar.IsOpen);
            int services = env.Main.ServicePanel.Services.Count;

            // F1 to F4 work with the menu open.
            Key(window, Avalonia.Input.Key.F1, PhysicalKey.F1);
            Assert.True(env.Show.State.Blank);
            Key(window, Avalonia.Input.Key.F1, PhysicalKey.F1);
            Assert.False(env.Show.State.Blank);
            Key(window, Avalonia.Input.Key.F2, PhysicalKey.F2);
            Assert.True(env.Show.State.Logo);
            Key(window, Avalonia.Input.Key.F2, PhysicalKey.F2);
            Assert.Equal(1, env.Show.State.Live!.Index);
            Key(window, Avalonia.Input.Key.F3, PhysicalKey.F3);
            Assert.Null(env.Show.State.Live);
            env.Show.Execute(new OutputLogo(true), CommandOrigin.Operator);
            Key(window, Avalonia.Input.Key.F4, PhysicalKey.F4);
            Assert.False(env.Show.State.Logo);

            // Space on a highlighted item is the menu's own key (or nothing), never "next slide".
            env.Show.Execute(new SlideGoto(before.Live.ItemId, 1), CommandOrigin.Operator);
            Shots.Settle();
            Key(window, Avalonia.Input.Key.Space, PhysicalKey.Space, " ");
            Assert.Equal(1, env.Show.State.Live!.Index);
            Assert.Equal(services, env.Main.ServicePanel.Services.Count);

            // With the menu closed the keys page again.
            bar.Close();
            window.Focus();
            Shots.Settle();
            Key(window, Avalonia.Input.Key.Space, PhysicalKey.Space, " ");
            Assert.Equal(2, env.Show.State.Live!.Index);
            window.Close();
        }
    }

    /// <summary>The audience button and menu item: on is what the engine confirmed, and without a chosen screen nothing switches on.</summary>
    [Fact]
    public async Task The_audience_screen_shows_the_confirmed_state_and_needs_a_chosen_screen()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        MainViewModel vm = env.Main;
        FakeOutputHost outputs = env.Host.OutputHost;
        OutputInfo display = outputs.Outputs[0];
        OutputInfo[] ndi = [.. outputs.Outputs.Skip(1)];
        outputs.Outputs = ndi;
        outputs.Raise();

        // No screen chosen: the command opens the Outputs page and switches nothing on.
        Assert.Equal(OutputScreenState.NoScreen, vm.AudienceOutput.ScreenState);
        Assert.Equal(Loc.Get("Shell.Output.Choose"), vm.AudienceOutput.ScreenActionText);
        Assert.Equal(Loc.Get("Shell.Output.NoScreen"), vm.AudienceOutput.ScreenHint);
        await vm.AudienceOutput.ToggleScreenCommand.ExecuteAsync(null);
        Assert.False(env.Prefs.Audience.ScreenEnabled);
        Assert.Single(env.Screens.Shown);
        Assert.NotEqual(true, outputs.Applied?.Audience.ScreenEnabled);

        // A screen that is not connected (any more) is no chosen screen. Its stored number may now be the number of another
        // monitor (here the operator's own, "m1"): the rectangle decides, there is no fallback.
        env.Prefs.Audience.MonitorId = "m1";
        env.Prefs.Audience.MonitorRect = "9000,0,1920,1080";
        Assert.Equal(OutputScreenState.NoScreen, vm.AudienceOutput.ScreenState);
        await vm.AudienceOutput.ToggleScreenCommand.ExecuteAsync(null);
        Assert.False(env.Prefs.Audience.ScreenEnabled);
        Assert.NotEqual(true, outputs.Applied?.Audience.ScreenEnabled);

        // Chosen and connected: off, and the command asks the engine. Until the engine confirms it, the state is "starting", not "on".
        ChooseProjector(env);
        Assert.Equal(OutputScreenState.Off, vm.AudienceOutput.ScreenState);
        Assert.Equal(Loc.Get("Shell.Output.TurnOn"), vm.AudienceOutput.ScreenActionText);
        Assert.Null(vm.AudienceOutput.ScreenHint);
        await outputs.ApplyAsync(env.Prefs.ToOutputSettings()); // as the application does with the stored settings at its start
        await vm.AudienceOutput.ToggleScreenCommand.ExecuteAsync(null);
        Assert.True(env.Prefs.Audience.ScreenEnabled);
        Assert.Equal(true, outputs.Applied?.Audience.ScreenEnabled);
        Assert.Equal(env.Host.OutputHost.Monitors[1].Rect, outputs.Applied?.Audience.MonitorRect);
        Assert.Equal(OutputScreenState.Starting, vm.AudienceOutput.ScreenState);
        Assert.False(vm.AudienceOutput.IsScreenOn);
        Assert.Equal(StatusLevel.Orange, vm.AudienceOutput.ScreenLevel);

        // An engine that is still starting reports a warning: that is not "on" either.
        outputs.Outputs = [display with { State = OutputState.Warning, Message = "Engine starting" }, .. ndi];
        outputs.Raise();
        Assert.Equal(OutputScreenState.Starting, vm.AudienceOutput.ScreenState);
        Assert.False(vm.AudienceOutput.IsScreenOn);
        Assert.Equal("Engine starting", vm.AudienceOutput.ScreenText);

        // The engine confirms: on, with the name of the screen.
        var changed = new List<string?>();
        vm.AudienceOutput.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        outputs.Outputs = [display, .. ndi];
        outputs.Raise();
        Assert.Contains(string.Empty, changed); // everything may have changed
        Assert.True(vm.AudienceOutput.IsScreenOn);
        Assert.Equal(StatusLevel.Green, vm.AudienceOutput.ScreenLevel);
        Assert.Contains("Projector (HDMI)", vm.AudienceOutput.ScreenText, StringComparison.Ordinal);
        Assert.Equal(Loc.Get("Shell.Output.TurnOff"), vm.AudienceOutput.ScreenActionText);

        // The engine reports a problem: red, with its message.
        outputs.Outputs = [display with { State = OutputState.Error, Message = "Monitor lost" }, .. ndi];
        outputs.Raise();
        Assert.Equal(OutputScreenState.Problem, vm.AudienceOutput.ScreenState);
        Assert.Equal(StatusLevel.Red, vm.AudienceOutput.ScreenLevel);
        Assert.Equal("Monitor lost", vm.AudienceOutput.ScreenText);

        // Switching off fails in the host: the screen is still on and is shown as on, and the preference is put back.
        outputs.Outputs = [display, .. ndi];
        outputs.Raise();
        outputs.ApplyError = new IOException("engine busy");
        await vm.AudienceOutput.ToggleScreenCommand.ExecuteAsync(null);
        Assert.True(env.Prefs.Audience.ScreenEnabled);
        Assert.Equal(true, outputs.Applied?.Audience.ScreenEnabled);
        Assert.True(vm.AudienceOutput.IsScreenOn);
        Assert.NotNull(vm.ErrorMessage);

        // Off again: the host is told, and "off" shows once the engine no longer shows the screen.
        outputs.ApplyError = null;
        await vm.AudienceOutput.ToggleScreenCommand.ExecuteAsync(null);
        Assert.Equal(false, outputs.Applied?.Audience.ScreenEnabled);
        Assert.False(env.Prefs.Audience.ScreenEnabled);
        Assert.True(vm.AudienceOutput.IsScreenOn);
        outputs.Outputs = ndi;
        outputs.Raise();
        Assert.Equal(OutputScreenState.Off, vm.AudienceOutput.ScreenState);

        // An edit on the Outputs page that waits for Apply is never sent along: the command opens that page instead.
        int shown = env.Screens.Shown.Count;
        vm.Settings.Outputs.Stream.NdiName = "half ty";
        Assert.True(vm.Settings.Outputs.HasPendingChanges);
        await vm.AudienceOutput.ToggleScreenCommand.ExecuteAsync(null);
        Assert.Equal(shown + 1, env.Screens.Shown.Count);
        Assert.False(env.Prefs.Audience.ScreenEnabled);
        Assert.NotEqual("half ty", outputs.Applied?.Stream.NdiName);

        // The NDI source is a line of its own, with what is the matter with it.
        Assert.Equal(StatusLevel.Orange, vm.StreamOutput.NdiLevel);
        Assert.Contains("No receiver", vm.StreamOutput.NdiText, StringComparison.Ordinal);
        env.Host.RemoteHost.ConnectedClients = [new ConnectedClient("d1", "Tablet (minister)", Pfc.Domain.RemoteRole.Remote, DateTimeOffset.UtcNow)];
        env.Host.RemoteHost.Raise();
        Assert.Equal("Tablet (minister)", Assert.Single(vm.PhoneLines).Text);
    }

    /// <summary>Stream and stage have the same two ways out as the audience: a screen and NDI, each with its own switch.</summary>
    [Fact]
    public async Task Every_output_goes_to_a_screen_or_over_ndi_from_the_tool_bar()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        MainViewModel vm = env.Main;
        FakeOutputHost outputs = env.Host.OutputHost;
        OutputInfo[] ndi = [.. outputs.Outputs.Skip(1)];
        outputs.Outputs = ndi;
        outputs.Raise();
        Assert.Equal(["Audience", "Stream", "Stage"], vm.OutputTools.Select(o => o.Name));

        // The stage on a screen: the other outputs are not touched.
        MonitorInfo projector = outputs.Monitors[1];
        env.Prefs.Stage.MonitorId = projector.Id;
        env.Prefs.Stage.MonitorRect = projector.Rect;
        Assert.Equal(OutputScreenState.Off, vm.StageOutput.ScreenState);
        await outputs.ApplyAsync(env.Prefs.ToOutputSettings());
        await vm.StageOutput.ToggleScreenCommand.ExecuteAsync(null);
        Assert.True(outputs.Applied!.Stage.ScreenEnabled);
        Assert.Equal(projector.Rect, outputs.Applied.Stage.MonitorRect);
        Assert.False(outputs.Applied.Audience.ScreenEnabled);
        Assert.False(outputs.Applied.Stream.ScreenEnabled);
        outputs.Outputs = [new OutputInfo("screen-stage", "Stage screen", OutputKind.Display, "Stage", 1920, 1080, 60, OutputState.Ok), .. ndi];
        outputs.Raise();
        Assert.True(vm.StageOutput.IsScreenOn);
        Assert.Equal(StatusLevel.Green, vm.StageOutput.Level);
        Assert.False(vm.AudienceOutput.IsScreenOn);

        // That monitor is taken now: the audience cannot go there, and the command opens the page that says why.
        ChooseProjector(env);
        Assert.Contains("Stage", vm.AudienceOutput.ScreenHint, StringComparison.Ordinal);
        int shown = env.Screens.Shown.Count;
        await vm.AudienceOutput.ToggleScreenCommand.ExecuteAsync(null);
        Assert.Equal(shown + 1, env.Screens.Shown.Count);
        Assert.False(env.Prefs.Audience.ScreenEnabled);
        Assert.False(outputs.Applied.Audience.ScreenEnabled);
        Assert.True(vm.Settings.Outputs.Audience.HasConflict);

        // The stream over NDI off and on again.
        Assert.True(vm.StreamOutput.IsNdiOn);
        Assert.Equal(StatusLevel.Orange, vm.StreamOutput.Level);
        await vm.StreamOutput.ToggleNdiCommand.ExecuteAsync(null);
        Assert.False(outputs.Applied!.Stream.NdiEnabled);
        Assert.True(outputs.Applied.Audience.NdiEnabled);
        outputs.Outputs = [.. outputs.Outputs.Where(o => o.Id != "ndi-stream")];
        outputs.Raise();
        Assert.Equal(StatusLevel.Grey, vm.StreamOutput.Level);
        Assert.Equal(Loc.Get("Shell.Output.Off"), vm.StreamOutput.NdiText);
        await vm.StreamOutput.ToggleNdiCommand.ExecuteAsync(null);
        Assert.True(outputs.Applied!.Stream.NdiEnabled);

        // The engine side closed the stage window: only that switch goes off.
        outputs.RaiseScreenClosed(Pfc.Engine.Client.OutputProfile.Stage);
        Assert.False(env.Prefs.Stage.ScreenEnabled);
        Assert.True(env.Prefs.Stage.NdiEnabled);
    }

    /// <summary>Two switches right after each other: one that fails goes back alone, and the other one stands.</summary>
    [Fact]
    public async Task A_switch_that_fails_does_not_touch_another_one()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        MainViewModel vm = env.Main;
        FakeOutputHost outputs = env.Host.OutputHost;
        outputs.Outputs = [];
        var stream = new TaskCompletionSource();
        outputs.OnSwitch = (output, _) => output == Pfc.Engine.Client.OutputProfile.Stream ? stream.Task : Task.CompletedTask;

        Task first = vm.StreamOutput.ToggleNdiCommand.ExecuteAsync(null);
        Task second = vm.StageOutput.ToggleNdiCommand.ExecuteAsync(null);
        Assert.False(env.Prefs.Stream.NdiEnabled);
        Assert.False(env.Prefs.Stage.NdiEnabled);
        stream.SetException(new IOException("engine busy"));
        await Task.WhenAll(first, second);

        Assert.True(env.Prefs.Stream.NdiEnabled);
        Assert.False(env.Prefs.Stage.NdiEnabled);
        Assert.True(outputs.Applied!.Stream.NdiEnabled);
        Assert.False(outputs.Applied.Stage.NdiEnabled);
    }

    /// <summary>A window that the operator closed with Esc stays closed, also when a switch of another output was still waiting for its turn.</summary>
    [Fact]
    public async Task A_window_closed_on_the_engine_side_does_not_come_back_with_a_waiting_switch()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        MainViewModel vm = env.Main;
        FakeOutputHost outputs = env.Host.OutputHost;
        ChooseProjector(env);
        env.Prefs.Audience.ScreenEnabled = true;
        await outputs.ApplyAsync(env.Prefs.ToOutputSettings());
        var turn = new TaskCompletionSource();
        outputs.OnSwitch = (_, _) => turn.Task;
        Task waiting = vm.StageOutput.ToggleNdiCommand.ExecuteAsync(null);

        // The application switched the window off already; the preference still says on, because the UI did not hear it yet.
        await outputs.ApplyAsync(outputs.Applied! with { Audience = outputs.Applied!.Audience with { ScreenEnabled = false } });
        turn.SetResult();
        await waiting;
        Assert.False(outputs.Applied!.Audience.ScreenEnabled);
        Assert.False(outputs.Applied.Stage.NdiEnabled);
    }

    /// <summary>With an edit waiting on the Outputs page the tool bar says "off", not "starting", after the window was closed.</summary>
    [Fact]
    public async Task A_closed_window_shows_as_off_at_once_while_an_edit_waits()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        MainViewModel vm = env.Main;
        FakeOutputHost outputs = env.Host.OutputHost;
        outputs.Outputs = [];
        ChooseProjector(env);
        env.Prefs.Audience.ScreenEnabled = true;
        vm.Settings.Outputs.Stream.NdiName = "half ty";
        OutputScreenState shown = vm.AudienceOutput.ScreenState;
        Assert.Equal(OutputScreenState.Starting, shown);
        vm.AudienceOutput.PropertyChanged += (_, _) => shown = vm.AudienceOutput.ScreenState;
        outputs.RaiseScreenClosed();
        Assert.Equal(OutputScreenState.Off, shown);
        Assert.True(vm.Settings.Outputs.HasPendingChanges);
    }

    /// <summary>File and Edit: services to open, the forms for rename and delete, a new text item, the arrangements of the song.</summary>
    [Fact]
    public async Task Services_and_arrangements_are_chosen_from_the_menu()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        MainViewModel vm = env.Main;
        await vm.Workspace.RenameAsync("Sunday_morning");
        await vm.Workspace.AddItemAsync(new Pfc.Domain.SongItem(env.Song1, "Standard"));
        string song = env.Show.State.Service!.Items[0].ItemId;
        env.Show.Execute(new SlideGoto(song, 1), CommandOrigin.Operator);
        await env.WaitForUiAsync(() => vm.Grid.Arrangement is not null);
        await vm.ServicePanel.RefreshServicesAsync();

        // Open service: every service, the open one checked; an underscore in a name is no access key.
        MenuEntry open = Assert.Single(vm.ServiceMenu);
        Assert.True(open.IsChecked);
        Assert.Equal("Sunday__morning", open.Header);
        vm.Menu.NewService.Execute(null);
        await env.WaitForUiAsync(() => vm.ServiceMenu.Count == 2 && vm.State.Service?.Name == Loc.Get("Service.NewName") && vm.ServiceMenu.Count(e => e.IsChecked) == 1);
        Assert.False(vm.ServiceMenu.Single(e => e.Title == "Sunday_morning").IsChecked);
        vm.ServiceMenu.Single(e => e.Title == "Sunday_morning").Command.Execute(null);
        await env.WaitForUiAsync(() => vm.State.Service?.Name == "Sunday_morning" && vm.ServiceMenu.Single(e => e.IsChecked).Title == "Sunday_morning");

        // Rename: the menu asks for the form with the present name filled in; the form uses the service panel's own command.
        var asked = new List<ServicePromptKind>();
        vm.ServicePromptRequested += asked.Add;
        vm.RenameServiceCommand.Execute(null);
        Assert.Equal("Sunday_morning", vm.ServicePanel.NameEdit);

        // A name that was typed and then given up is forgotten: it does not name the next new service.
        vm.ServicePanel.NameEdit = "Abandoned";
        vm.ServicePromptClosed();
        Assert.Equal("Sunday_morning", vm.ServicePanel.NameEdit);
        vm.RenameServiceCommand.Execute(null);
        Assert.Same(vm.ServicePanel.RenameServiceCommand, vm.Menu.RenameServiceNow);
        vm.ServicePanel.NameEdit = "Sunday evening";
        vm.Menu.RenameServiceNow.Execute(null);
        await env.WaitForUiAsync(() => vm.State.Service?.Name == "Sunday evening");

        // Arrangement: the named arrangements of the song; choosing one leaves the live slide alone.
        // Every edit of the service compiles it again and then loads the arrangements anew in the background.
        await env.WaitForUiAsync(() => vm.Grid.Arrangement is { } a && vm.ArrangementMenu.Count > 1
            && vm.ArrangementMenu.Select(e => e.Title).SequenceEqual(a.Names)
            && vm.ArrangementMenu.Single(e => e.IsChecked).Title == a.SelectedArrangement);
        SlideRef? live = env.Show.State.Live;
        Assert.NotNull(live);
        vm.ArrangementMenu[0].Command.Execute(null);
        await env.WaitForUiAsync(() => vm.Grid.Arrangement?.SelectedArrangement == ArrangementEditorViewModel.NaturalOrder
            && vm.ArrangementMenu.Single(e => e.IsChecked).Title == ArrangementEditorViewModel.NaturalOrder);
        Assert.Equal(live.Slide, env.Show.State.Live!.Slide);

        // New text item brings the place forward where it is typed.
        env.Prefs.SourcePanelVisible = false;
        vm.NewTextItemCommand.Execute(null);
        Assert.True(env.Prefs.SourcePanelVisible);
        Assert.Equal(2, vm.Library.SelectedTab);

        // Delete: the menu asks first; only the answer of the form deletes.
        vm.DeleteServiceCommand.Execute(null);
        Assert.Equal([ServicePromptKind.Rename, ServicePromptKind.Rename, ServicePromptKind.Delete], asked);
        Assert.Equal("Sunday evening", vm.State.Service!.Name);
        vm.ConfirmDeleteServiceCommand.Execute(null);
        await env.WaitForUiAsync(() => vm.State.Service?.Name != "Sunday evening" && vm.ServiceMenu.All(e => e.Title != "Sunday evening"));
    }

    /// <summary>The form for rename and delete is shown below the menu bar, not as a modal dialog.</summary>
    [AvaloniaFact]
    public async Task Rename_and_delete_ask_in_a_form_below_the_menu()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            // A text item is selected: on a song with a named arrangement the arrangement box of version 0.1 keeps saving the
            // service after a rename (work package UX3 replaces that box).
            string text = env.Show.State.Service!.Items[0].ItemId;
            env.Show.Execute(new SlideGoto(text, 0), CommandOrigin.Operator);
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return env.Main.Grid.Arrangement is null;
            });
            env.Main.RenameServiceCommand.Execute(null);
            Shots.Settle();
            TextBox box = Assert.IsType<TextBox>(window.FocusManager?.GetFocusedElement());
            Assert.Equal(env.Main.ServicePanel.ServiceName, box.Text);
            Shots.Shot(window, "shell-rename-service");

            // Typing in the form does not page; Enter renames and closes the form.
            int index = env.Show.State.Live!.Index;
            box.Text = "Easter";
            Key(window, Avalonia.Input.Key.Space, PhysicalKey.Space, " ");
            Assert.Equal(index, env.Show.State.Live!.Index);
            Key(window, Avalonia.Input.Key.Enter, PhysicalKey.Enter);
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return env.Show.State.Service?.Name.StartsWith("Easter", StringComparison.Ordinal) == true;
            });

            // The Rename button itself, with the mouse: the form closes and the command still runs.
            env.Main.RenameServiceCommand.Execute(null);
            Shots.Settle();
            Assert.IsType<TextBox>(window.FocusManager?.GetFocusedElement()).Text = "Pentecost";
            Click(window, Named(window.MenuBar, "RenameButton"));
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return env.Show.State.Service?.Name == "Pentecost";
            });
            Assert.False(Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout(Bar(window))!.IsOpen);

            // Delete asks first; Cancel keeps the service, the Delete button of the form deletes it.
            env.Main.DeleteServiceCommand.Execute(null);
            Shots.Settle();
            Shots.Shot(window, "shell-delete-service");
            Click(window, Named(window.MenuBar, "DeleteCancel"));
            Assert.Equal("Pentecost", env.Show.State.Service!.Name);
            env.Main.DeleteServiceCommand.Execute(null);
            Shots.Settle();
            Click(window, Named(window.MenuBar, "DeleteButton"));
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return env.Show.State.Service?.Name != "Pentecost";
            });
            window.Close();
        }
    }

    /// <summary>The buttons inside the popovers of the tool bar do their work when they are really clicked, and close the popover.</summary>
    [AvaloniaFact]
    public async Task The_buttons_in_the_popovers_work_when_clicked()
    {
        (TestEnv env, MainWindow window, WindowScreenService screens) = await Shots.OpenAsync("en");
        await using (env)
        {
            FakeOutputHost outputs = env.Host.OutputHost;
            outputs.Outputs = [.. outputs.Outputs.Skip(1)];
            outputs.Raise();
            ChooseProjector(env);
            Shots.Settle();

            Button audience = Tool(window, "AudienceTool");
            audience.Flyout!.ShowAt(audience);
            Shots.Settle();
            Button action = Named(window, "ScreenAction");
            Assert.Equal(Loc.Get("Shell.Output.TurnOn"), action.Content);
            Click(window, action);
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return outputs.Applied?.Audience.ScreenEnabled == true;
            });
            Assert.True(env.Prefs.Audience.ScreenEnabled);
            Assert.False(audience.Flyout.IsOpen);

            Button phones = Named(window.Toolbar, "PhonesButton");
            phones.Flyout!.ShowAt(phones);
            Shots.Settle();
            Click(window, window.GetVisualDescendants().OfType<Button>().Single(b => ReferenceEquals(b.Content, Loc.Get("Shell.Popover.Phones")) || (b.Content as string) == Loc.Get("Shell.Popover.Phones")));
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return screens.Last?.ScreenViewModel is SettingsViewModel;
            });
            Assert.False(phones.Flyout.IsOpen);
            screens.Last!.Close();
            window.Close();
        }
    }

    /// <summary>View and Live: the check marks follow the preferences, and the slides step between the sizes.</summary>
    [Fact]
    public async Task View_and_live_switches_follow_the_preferences()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        MainViewModel vm = env.Main;
        vm.ToggleSourcePanelCommand.Execute(null);
        vm.Menu.ToggleArrangementBar.Execute(null);
        vm.ToggleLiveColumnCommand.Execute(null);
        vm.TogglePreviewModeCommand.Execute(null);
        vm.ToggleStopAtEndCommand.Execute(null);
        Assert.False(vm.ShowSourcePanel);
        Assert.False(vm.ShowArrangementBar);
        Assert.False(vm.ShowLiveColumn);
        Assert.True(vm.PreviewMode);
        Assert.Null(vm.TakeHint);
        Assert.True(env.Prefs.StopAtEndOfItem);
        vm.ToggleSourcePanelCommand.Execute(null);
        Assert.True(vm.ShowSourcePanel);

        // The slide view and the slide size are the slide grid's own commands; the menu shows their state and their limits.
        Assert.Same(vm.Grid.SetSlideViewCommand, vm.Menu.SetSlideView);
        Assert.Same(vm.Grid.LargerSlidesCommand, vm.Menu.LargerSlides);
        Assert.Same(vm.Grid.SmallerSlidesCommand, vm.Menu.SmallerSlides);
        Assert.True(vm.IsGridView);
        vm.Menu.SetSlideView.Execute(SlideViews.List);
        Assert.True(vm.IsListView);
        Assert.False(vm.IsGridView);
        vm.Menu.SetSlideView.Execute(SlideViews.Text);
        Assert.True(vm.IsTextView);

        int width = env.Prefs.TileWidth;
        vm.Menu.LargerSlides.Execute(null);
        Assert.True(env.Prefs.TileWidth > width);
        env.Prefs.TileWidth = UiPreferences.MinTileWidth;
        Assert.False(vm.CanSmallerSlides);
        Assert.False(vm.Menu.SmallerSlides.CanExecute(null));
        Assert.Equal(Loc.Get("Shell.Why.Smallest"), vm.SmallerSlidesHint);
        Assert.Null(vm.LargerSlidesHint);
        env.Prefs.TileWidth = UiPreferences.MaxTileWidth;
        Assert.False(vm.CanLargerSlides);
        Assert.False(vm.Menu.LargerSlides.CanExecute(null));
        Assert.NotNull(vm.LargerSlidesHint);
    }

    /// <summary>The import from SongSelect has its place under File, Import, next to the other imports; Help opens its screens.</summary>
    [AvaloniaFact]
    public async Task Imports_are_together_under_file_and_help_opens_its_screens()
    {
        (TestEnv env, MainWindow window, WindowScreenService screens) = await Shots.OpenAsync("en");
        await using (env)
        {
            MainViewModel vm = env.Main;
            MenuItem file = Bar(window).Items.OfType<MenuItem>().First();
            MenuItem import = file.Items.OfType<MenuItem>().Single(i => (string?)i.Header == Loc.Get("Shell.Menu.Import"));
            Assert.Equal(
                [vm.OpenImportCommand, vm.OpenImportCommand, vm.OpenBibleDownloadsCommand, vm.OpenSongSelectCommand],
                import.Items.OfType<MenuItem>().Select(i => i.Command));

            // "Download free Bibles" opens the Bible workspace on its downloads page.
            MenuItem download = Item(window, "Shell.Menu.DownloadBibles");
            Assert.Same(vm.OpenBibleDownloadsCommand, download.Command);
            Assert.False(vm.IsBibleWorkspace);
            download.Command!.Execute(download.CommandParameter);
            Shots.Settle();
            Assert.True(vm.IsBibleWorkspace);
            Assert.True(vm.Bible.IsDownloadsOpen);
            Assert.DoesNotContain(file.Items.OfType<MenuItem>(), i => ReferenceEquals(i.Command, vm.OpenSongSelectCommand));
            Assert.Single(Leaves(Bar(window)), i => ReferenceEquals(i.Command, vm.OpenSongSelectCommand));

            vm.OpenShortcutsCommand.Execute(null);
            Shots.Settle();
            var shortcuts = Assert.IsType<ShortcutsViewModel>(screens.Last!.ScreenViewModel);
            Assert.Equal(3, shortcuts.Groups.Count);
            Assert.All(shortcuts.Groups.SelectMany(g => g.Rows), r => Assert.DoesNotContain('_', r.Action));
            Assert.Contains(shortcuts.Groups[0].Rows, r => r.Keys == "F1" && r.Action == "Blank");
            Assert.Equal(vm.EditWorkspace.IsAvailable, shortcuts.Groups[2].Rows.Any(r => r.Keys == "Ctrl+2"));
            Assert.Equal(vm.BibleWorkspace.IsAvailable, shortcuts.Groups[2].Rows.Any(r => r.Keys == "Ctrl+3"));
            Assert.Equal(760, screens.Last.Width);
            screens.Last.Close();

            vm.OpenAboutCommand.Execute(null);
            Shots.Settle();
            var about = Assert.IsType<AboutViewModel>(screens.Last!.ScreenViewModel);
            Assert.Matches(@"^Version \d+\.\d+", about.Version);
            Assert.DoesNotContain('+', about.Version);
            screens.Last.Close();
            window.Close();
        }
    }
}
