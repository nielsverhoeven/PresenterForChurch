// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Pfc.Domain;
using Pfc.Show;
using Xunit.Abstractions;
using EngineV1 = Pfc.Engine.V1;

namespace Pfc.Engine.Client.Tests;

/// <summary>Bridge ordering, theme snapshots, screen target mapping and ring folder clean-up.</summary>
public class ReviewFixTests(ITestOutputHelper output)
{
    private static ShowController Loaded(params string[] slides)
    {
        var show = new ShowController();
        Assert.True(show.Execute(new ServiceLoad(BridgeTests.Service(slides)), CommandOrigin.Operator).Succeeded);
        return show;
    }

    [Fact]
    public async Task ForceResend_racing_a_state_change_never_leaves_an_older_scene_on_the_sink()
    {
        int stale = 0;
        const int runs = 3000;
        for (int i = 0; i < runs; i++)
        {
            using ShowController show = Loaded("one", "two");
            var sink = new FakeSink();
            using var bridge = new ShowEngineBridge(show, sink, _ => Theme.Default, null, new BridgeOptions { Prewarm = false });
            bridge.Start();
            Task force = Task.Run(bridge.ForceResend);
            Task next = Task.Run(() => show.Execute(new SlideNext(), CommandOrigin.Operator));
            await Task.WhenAll(force, next);
            // The last scene the engine got must be the scene of the final state.
            if (sink.Scenes[^1].Scene.Slide?.Text != "one")
            {
                stale++;
            }
        }

        output.WriteLine($"stale final scenes: {stale} of {runs}");
        Assert.Equal(0, stale);
    }

    [Fact]
    public void Scenes_reach_the_sink_in_sequence_order_with_concurrent_producers()
    {
        using ShowController show = Loaded("a", "b", "c", "d", "e", "f", "g", "h");
        var sink = new FakeSink();
        using var bridge = new ShowEngineBridge(show, sink, _ => Theme.Default, null, new BridgeOptions { Prewarm = false });
        bridge.Start();
        Parallel.For(0, 200, i =>
        {
            show.Execute(i % 3 == 0 ? new SlidePrev() : new SlideNext(), CommandOrigin.Operator);
            if (i % 5 == 0)
            {
                bridge.ForceResend();
            }
        });
        // After everything settled the sink shows what the state says.
        string? expected = show.State.Live?.Text;
        Assert.Equal(expected, sink.Scenes[^1].Scene.Slide?.Text);
    }

    [Fact]
    public void Editing_or_deleting_the_theme_of_the_live_item_sends_nothing_and_later_resends_keep_the_old_look()
    {
        var themes = new Dictionary<long, Theme> { [4] = Theme.Default with { Id = 4, BackgroundColor = "#2040C0" } };
        Theme Resolve(long? id) => id is { } i && themes.TryGetValue(i, out Theme? t) ? t : Theme.Default;
        var show = new ShowController(new ShowOptions(ThemeResolver: Resolve));
        var item = new CompiledServiceItem("T", ServiceItemKind.TextSlides, "Themed", 4, [new Slide("S1", "one"), new Slide("S2", "two")]);
        show.Execute(new ServiceLoad(new CompiledService(1, "Test", [item])), CommandOrigin.Operator);
        var sink = new FakeSink();
        using var bridge = new ShowEngineBridge(show, sink, Resolve, null, new BridgeOptions { Prewarm = false });
        bridge.Start();
        show.Execute(new SlideNext(), CommandOrigin.Operator);
        int sentWhileLive = sink.SceneCount;
        EngineV1.Color blue = sink.Scenes[^1].Scene.Background.Color;
        Assert.Equal((0x20u, 0x40u, 0xC0u), (blue.R, blue.G, blue.B));

        themes[4] = themes[4] with { BackgroundColor = "#AA0000" };
        themes.Remove(4);
        Assert.Equal(sentWhileLive, sink.SceneCount); // nothing was sent for the edit or the delete

        show.Execute(new OutputBlank(true), CommandOrigin.Operator);
        show.Execute(new OutputBlank(false), CommandOrigin.Operator);
        show.Execute(new OutputClear(ClearLayer.Slide), CommandOrigin.Operator);
        foreach ((EngineV1.Scene scene, _) in sink.Scenes.Skip(sentWhileLive - 1))
        {
            Assert.Equal((0x20u, 0x40u, 0xC0u), (scene.Background.Color.R, scene.Background.Color.G, scene.Background.Color.B));
        }

        // The next slide uses what the library has now: the theme is gone, so the default theme.
        show.Execute(new SlideNext(), CommandOrigin.Operator);
        show.Execute(new SlidePrev(), CommandOrigin.Operator);
        Assert.Equal((0u, 0u, 0u), (sink.Scenes[^1].Scene.Background.Color.R, sink.Scenes[^1].Scene.Background.Color.G, sink.Scenes[^1].Scene.Background.Color.B));
    }

    [Fact]
    public void The_logo_screen_scene_carries_the_logo_path_and_the_theme_background()
    {
        using ShowController show = Loaded("one");
        var sink = new FakeSink();
        using var bridge = new ShowEngineBridge(show, sink, _ => Theme.Default with { BackgroundColor = "#102030" }, new SceneOptions(LogoPath: "/logo.png"), new BridgeOptions { Prewarm = false });
        bridge.Start();
        show.Execute(new SlideNext(), CommandOrigin.Operator);
        show.Execute(new OutputLogo(true), CommandOrigin.Operator);
        EngineV1.Scene s = sink.Scenes[^1].Scene;
        Assert.True(s.Overlay.LogoVisible);
        Assert.Equal("/logo.png", s.Overlay.LogoPath);
        Assert.Equal(0x10u, s.Background.Color.R);
        Assert.NotNull(s.Slide); // the engine hides it on Audience and Stream
    }

    [Fact]
    public void A_screen_target_sends_the_monitor_rectangle_besides_the_index()
    {
        using var rings = RingDirectory.Create();
        OutputPlan plan = OutputPlan.CreateDefault(rings, new OutputPlanOptions
        {
            AudienceScreen = true,
            AudienceMonitorIndex = 1,
            AudienceMonitorRect = new MonitorRect(1920, 0, 2560, 1440),
            AudienceMonitorName = "HDMI-1",
            AudienceMonitorLayout = "0,0,1920,1080;1920,0,2560,1440",
        });
        EngineV1.Display d = plan.Find(OutputPlan.Ids.AudienceScreen)!.ToProto().Display;
        Assert.Equal(1, d.MonitorIndex);
        Assert.Equal((1920, 0, 2560u, 1440u), (d.MonitorRect.X, d.MonitorRect.Y, d.MonitorRect.Width, d.MonitorRect.Height));
        Assert.Equal("HDMI-1", d.MonitorName);
        Assert.Equal([(0, 1920u), (1920, 2560u)], d.MonitorLayout.Select(l => (l.X, l.Width)));
        OutputPlan unreadable = OutputPlan.CreateDefault(rings, new OutputPlanOptions
        {
            AudienceScreen = true,
            AudienceMonitorRect = new MonitorRect(0, 0, 1, 1),
            AudienceMonitorLayout = "nonsense",
        });
        Assert.Throws<InvalidOperationException>(() => unreadable.Find(OutputPlan.Ids.AudienceScreen)!.ToProto());
        OutputPlan without = OutputPlan.CreateDefault(rings, new OutputPlanOptions { AudienceScreen = true });
        Assert.Null(without.Find(OutputPlan.Ids.AudienceScreen)!.ToProto().Display.MonitorRect);
    }

    [Fact]
    public void Ring_folders_of_dead_processes_are_removed_at_start_but_live_and_foreign_ones_stay()
    {
        string parent = Path.Combine(Path.GetTempPath(), "pfc-ringtest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        try
        {
            static string Make(string parent, string name)
            {
                string dir = Path.Combine(parent, name);
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, "x.ring"), new byte[4096]);
                return dir;
            }

            // A pid that does not exist: start a short process and wait for it to end.
            using Process quick = Process.Start(new ProcessStartInfo(OperatingSystem.IsWindows() ? "cmd" : "true", OperatingSystem.IsWindows() ? "/c exit" : string.Empty) { UseShellExecute = false })!;
            string quickName = RingDirectory.FolderNameFor(quick.Id);
            quick.WaitForExit();
            string dead = Make(parent, quickName);
            string deadEarlierForm = Make(parent, $"pfc-{quick.Id}-{Guid.NewGuid():N}");
            string mine = Make(parent, RingDirectory.FolderNameFor(Environment.ProcessId));
            string foreign = Path.Combine(parent, "pfc-notes");
            Directory.CreateDirectory(foreign);
            string notGuid = Path.Combine(parent, "pfc-12-abc");
            Directory.CreateDirectory(notGuid);

            // Another live process whose name says nothing (a test runner, a second instance): its folder stays. The
            // same pid with another start moment is a reused pid: that folder goes.
            using Process other = Process.Start(OperatingSystem.IsWindows()
                ? new ProcessStartInfo("ping", "-n 60 127.0.0.1") { UseShellExecute = false, RedirectStandardOutput = true }
                : new ProcessStartInfo("sleep", "60") { UseShellExecute = false })!;
            try
            {
                string liveName = RingDirectory.FolderNameFor(other.Id);
                string[] parts = liveName.Split('-');
                Assert.NotEqual("0", parts[2]); // the start moment of another process can be read
                string live = Make(parent, liveName);
                string liveEarlierForm = Make(parent, $"pfc-{other.Id}-{Guid.NewGuid():N}");
                long otherStart = long.Parse(parts[2], System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture);
                string reused = Make(parent, $"pfc-{other.Id}-{otherStart - 12345:x}-{Guid.NewGuid():N}");

                int removed = RingDirectory.CleanStale(parent);
                Assert.False(Directory.Exists(dead), "dead process: removed");
                Assert.False(Directory.Exists(deadEarlierForm), "dead process, earlier name form: removed");
                Assert.True(Directory.Exists(mine), "this process: kept");
                Assert.True(Directory.Exists(live), "another live process, whatever its name: kept");
                Assert.True(Directory.Exists(liveEarlierForm), "a live pid without a start moment: kept");
                Assert.False(Directory.Exists(reused), "the pid now belongs to a process that started at another moment: removed");
                Assert.True(Directory.Exists(foreign) && Directory.Exists(notGuid), "not ring folders: kept");
                Assert.Equal(3, removed);
            }
            finally
            {
                other.Kill();
                other.WaitForExit();
            }

            // Once that process is gone its folders go too.
            Assert.Equal(2, RingDirectory.CleanStale(parent));

            // Create() cleans up as well.
            string dead2 = Make(parent, quickName);
            using RingDirectory fresh = RingDirectory.Create(parent);
            Assert.False(Directory.Exists(dead2));
            Assert.True(Directory.Exists(fresh.Path));
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }
}
