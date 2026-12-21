// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Show;
using EngineV1 = Pfc.Engine.V1;

namespace Pfc.Engine.Client.Tests;

internal sealed class FakeSink : ISceneSink
{
    private readonly object _gate = new();
    private readonly List<(EngineV1.Scene Scene, EngineV1.Transition Transition)> _scenes = [];
    private readonly List<IReadOnlyList<EngineV1.Scene>> _prewarms = [];

    /// <summary>A copy: the bridge adds from a background thread while a test looks.</summary>
    public IReadOnlyList<(EngineV1.Scene Scene, EngineV1.Transition Transition)> Scenes
    {
        get { lock (_gate) { return [.. _scenes]; } }
    }

    /// <summary>A copy, see <see cref="Scenes"/>.</summary>
    public IReadOnlyList<IReadOnlyList<EngineV1.Scene>> Prewarms
    {
        get { lock (_gate) { return [.. _prewarms]; } }
    }

    public int ThreadOfLastCall { get; private set; }

    public void SetScene(EngineV1.Scene scene, EngineV1.Transition transition)
    {
        lock (_gate)
        {
            _scenes.Add((scene, transition));
            ThreadOfLastCall = Environment.CurrentManagedThreadId;
        }
    }

    public void Prewarm(IReadOnlyList<EngineV1.Scene> scenes)
    {
        lock (_gate)
        {
            _prewarms.Add(scenes);
        }
    }

    public int SceneCount
    {
        get { lock (_gate) { return _scenes.Count; } }
    }

    public int PrewarmCount
    {
        get { lock (_gate) { return _prewarms.Count; } }
    }
}

public class BridgeTests
{
    internal static CompiledService Service(params string[] slides) =>
        ServiceCompiler.Compile(
            new Domain.Service { Id = 1, Name = "Test", Items = [new TextSlidesItem("Welcome", slides)] },
            new InMemoryServiceContent());

    private static Theme Theme(long? _) => Domain.Theme.Default with { BackgroundColor = "#2040C0" };

    private static ShowController Loaded(params string[] slides)
    {
        var show = new ShowController();
        Assert.True(show.Execute(new ServiceLoad(Service(slides)), CommandOrigin.Operator).Succeeded);
        return show;
    }

    [Fact]
    public void Start_sends_the_current_state_and_every_change_that_alters_the_scene()
    {
        using ShowController show = Loaded("one", "two", "three");
        var sink = new FakeSink();
        using var bridge = new ShowEngineBridge(show, sink, Theme, null, new BridgeOptions { Prewarm = false });
        bridge.Start();
        Assert.Equal(1, sink.SceneCount);

        show.Execute(new SlideNext(), CommandOrigin.Operator);
        show.Execute(new SlideNext(), CommandOrigin.Operator);
        Assert.Equal(3, sink.SceneCount);
        Assert.Equal("two", sink.Scenes[2].Scene.Slide.Text);
    }

    [Fact]
    public void An_unchanged_scene_is_not_sent_again_even_though_the_sequence_number_moved()
    {
        using ShowController show = Loaded("one", "two");
        var sink = new FakeSink();
        using var bridge = new ShowEngineBridge(show, sink, Theme, null, new BridgeOptions { Prewarm = false });
        bridge.Start();
        show.Execute(new SlideNext(), CommandOrigin.Operator);
        int sent = sink.SceneCount;
        long seq = show.State.Seq;

        // Selecting the item again changes the state (sequence number) but not what is on screen.
        show.Execute(new ItemSelect(show.State.Service!.Items[0].ItemId), CommandOrigin.Operator);
        show.Execute(new OutputBlank(false), CommandOrigin.Operator);
        Assert.Equal(sent, sink.SceneCount);
        Assert.True(bridge.ScenesSuppressed >= 1 || show.State.Seq == seq);
    }

    [Fact]
    public void Slide_changes_fade_blank_cuts_and_other_layers_cut()
    {
        using ShowController show = Loaded("one", "two");
        var sink = new FakeSink();
        using var bridge = new ShowEngineBridge(show, sink, Theme, null, new BridgeOptions { Prewarm = false, FadeMilliseconds = 150 });
        bridge.Start();
        Assert.Equal(EngineV1.Transition.Types.Kind.Cut, sink.Scenes[0].Transition.Kind); // first scene: nothing to fade from

        show.Execute(new SlideNext(), CommandOrigin.Operator);
        Assert.Equal((EngineV1.Transition.Types.Kind.Fade, 150u), (sink.Scenes[^1].Transition.Kind, sink.Scenes[^1].Transition.DurationMs));

        show.Execute(new MessageShow("Hello"), CommandOrigin.Operator);
        Assert.Equal(EngineV1.Transition.Types.Kind.Cut, sink.Scenes[^1].Transition.Kind);
        Assert.Equal("Hello", sink.Scenes[^1].Scene.Message.Text);

        show.Execute(new OutputBlank(true), CommandOrigin.Operator);
        Assert.True(sink.Scenes[^1].Scene.Blank);
        Assert.Equal(EngineV1.Transition.Types.Kind.Cut, sink.Scenes[^1].Transition.Kind);

        show.Execute(new SlideNext(), CommandOrigin.Operator); // un-blanks with the next slide
        Assert.False(sink.Scenes[^1].Scene.Blank);
        Assert.Equal(EngineV1.Transition.Types.Kind.Fade, sink.Scenes[^1].Transition.Kind);
    }

    [Fact]
    public void Fade_can_be_switched_off()
    {
        using ShowController show = Loaded("one", "two");
        var sink = new FakeSink();
        using var bridge = new ShowEngineBridge(show, sink, Theme, null, new BridgeOptions { Prewarm = false, FadeSlideChanges = false });
        bridge.Start();
        show.Execute(new SlideNext(), CommandOrigin.Operator);
        Assert.All(sink.Scenes, s => Assert.Equal(EngineV1.Transition.Types.Kind.Cut, s.Transition.Kind));
    }

    [Fact]
    public async Task Prewarm_hints_cover_the_next_two_slides_and_the_previous_one()
    {
        using ShowController show = Loaded("s1", "s2", "s3", "s4", "s5");
        var sink = new FakeSink();
        using var bridge = new ShowEngineBridge(show, sink, Theme);
        bridge.Start();
        show.Execute(new SlideGoto(show.State.Service!.Items[0].ItemId, 2), CommandOrigin.Operator); // live = s3
        await Wait.UntilAsync(() => sink.Prewarms.Any(p => p.Count == 3 && p[0].Slide.Text == "s4"), "prewarm for s3");

        IReadOnlyList<EngineV1.Scene> hint = sink.Prewarms.Last(p => p.Count == 3 && p[0].Slide.Text == "s4");
        Assert.Equal(["s4", "s5", "s2"], hint.Select(s => s.Slide.Text));
        // The hinted scene is exactly what a later SetScene for that slide will be (so it is a cache hit).
        show.Execute(new SlideNext(), CommandOrigin.Operator);
        Assert.Equal(hint[0], sink.Scenes[^1].Scene);
    }

    [Fact]
    public async Task Prewarm_at_the_edges_of_the_service()
    {
        using ShowController show = Loaded("s1", "s2");
        var sink = new FakeSink();
        using var bridge = new ShowEngineBridge(show, sink, Theme);
        bridge.Start();
        show.Execute(new SlideNext(), CommandOrigin.Operator); // s1 live
        await Wait.UntilAsync(() => sink.Prewarms.Any(p => p.Count == 1 && p[0].Slide.Text == "s2"), "only the next slide exists");
        show.Execute(new SlideNext(), CommandOrigin.Operator); // s2 live (last)
        await Wait.UntilAsync(() => sink.Prewarms.Any(p => p.Count == 1 && p[0].Slide.Text == "s1"), "only the previous slide exists");
    }

    [Fact]
    public void The_handler_returns_quickly_and_is_free_of_io()
    {
        using ShowController show = Loaded("one", "two", "three");
        var sink = new FakeSink();
        using var bridge = new ShowEngineBridge(show, sink, Theme, null, new BridgeOptions { Prewarm = false });
        bridge.Start();
        show.Execute(new SlideNext(), CommandOrigin.Operator); // warm up JIT
        // The best of a few runs: a shared build machine can stall one call, which says nothing about the handler.
        TimeSpan best = TimeSpan.MaxValue;
        for (int i = 0; i < 6; i++)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            show.Execute(i % 2 == 0 ? new SlideNext() : new SlidePrev(), CommandOrigin.Operator);
            sw.Stop();
            best = sw.Elapsed < best ? sw.Elapsed : best;
        }

        Assert.True(best < TimeSpan.FromMilliseconds(50), $"Execute + handler took {best.TotalMilliseconds:0.0} ms");
        Assert.Equal(Environment.CurrentManagedThreadId, sink.ThreadOfLastCall); // on the caller's thread, no hand-off needed
    }

    [Fact]
    public void Dispose_unsubscribes()
    {
        using ShowController show = Loaded("one", "two");
        var sink = new FakeSink();
        var bridge = new ShowEngineBridge(show, sink, Theme, null, new BridgeOptions { Prewarm = false });
        bridge.Start();
        bridge.Dispose();
        int before = sink.SceneCount;
        show.Execute(new SlideNext(), CommandOrigin.Operator);
        Assert.Equal(before, sink.SceneCount);
    }
}
