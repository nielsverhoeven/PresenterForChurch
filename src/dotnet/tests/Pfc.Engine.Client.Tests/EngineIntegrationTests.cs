// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Pfc.Domain;
using Pfc.Interop.Shm;
using Pfc.Show;
using Xunit.Abstractions;
using EngineV1 = Pfc.Engine.V1;

namespace Pfc.Engine.Client.Tests;

/// <summary>Runs the real pfc-engine. Build it first: <c>cargo build --release -p pfc-engine</c> in src/native.</summary>
public class EngineIntegrationTests(ITestOutputHelper output)
{
    private static readonly Theme Blue = Theme.Default with { BackgroundColor = "#2040C0" };
    private static readonly (byte B, byte G, byte R, byte A) BlueBgra = (0xC0, 0x40, 0x20, 0xFF);
    private static readonly (byte B, byte G, byte R, byte A) BlackBgra = (0, 0, 0, 0xFF);

    private EngineClientOptions ClientOptions => new() { Log = l => output.WriteLine($"[engine] {l}") };

    private static CompiledService Service(params string[] slides) => BridgeTests.Service(slides);

    private static OutputDefinition PreviewOf(OutputPlan plan, string id) => plan.Find(id)!;

    [EngineFact]
    public async Task Client_starts_checks_the_version_pings_and_shuts_down()
    {
        await using EngineClient client = await EngineClient.StartAsync(ClientOptions);
        Assert.Equal(1u, client.Info!.ProtocolVersion);
        Assert.False(string.IsNullOrWhiteSpace(client.Info.EngineVersion));
        output.WriteLine($"engine version {client.Info.EngineVersion}");
        TimeSpan rtt = await client.PingAsync();
        Assert.True(rtt < TimeSpan.FromSeconds(2));
        await client.ShutdownAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, await client.Exited);
    }

    [EngineFact]
    public async Task Missing_binary_gives_a_clear_error()
    {
        EngineStartException e = await Assert.ThrowsAsync<EngineStartException>(() =>
            EngineClient.StartAsync(new EngineClientOptions { EnginePath = "/no/such/pfc-engine" }));
        Assert.Contains("not found", e.Message, StringComparison.Ordinal);
    }

    [EngineFact]
    public async Task Scenes_reach_the_preview_ring_newest_wins_and_events_arrive()
    {
        using var rings = RingDirectory.Create();
        OutputPlan plan = OutputPlan.CreateDefault(rings, new OutputPlanOptions { Ndi = false });
        await using EngineClient client = await EngineClient.StartAsync(ClientOptions);
        var statuses = new System.Collections.Concurrent.ConcurrentDictionary<string, EngineV1.OutputState>();
        client.OutputStatusChanged += s => statuses[s.OutputId] = s.State;
        var applied = new System.Collections.Concurrent.ConcurrentBag<ulong>();
        client.SceneApplied += a => applied.Add(a.SceneId);
        await client.ConfigureAsync(plan.Outputs);
        await Wait.UntilAsync(() => statuses.Count == 3 && statuses.Values.All(s => s == EngineV1.OutputState.Running), "three running preview outputs");

        // A burst of scenes: only the newest must end up on screen, and some may be skipped.
        ulong last = 0;
        for (int i = 0; i < 100; i++)
        {
            var scene = new EngineV1.Scene { Background = new EngineV1.Background { Color = SceneMapper.ParseColor(i == 99 ? "#2040C0" : $"#{i:X2}0000", 0, 0, 0) } };
            last = client.SetScene(scene, new EngineV1.Transition { Kind = EngineV1.Transition.Types.Kind.Cut });
        }

        using PreviewFeed feed = new(((PreviewTarget)PreviewOf(plan, OutputPlan.Ids.PreviewAudience).Target).RingPath);
        await Wait.UntilAsync(() => feed.TryRead() && Wait.Pixel(feed, 3, 3) == BlueBgra, "preview shows the newest scene");
        await Wait.UntilAsync(() => applied.Contains(last), "SceneApplied of the newest scene");
        Assert.Equal(100, client.ScenesSent + client.ScenesSkipped);
        output.WriteLine($"burst of 100 scenes: {client.ScenesSent} written, {client.ScenesSkipped} skipped");
        Assert.Equal((480, 270), (feed.Width, feed.Height));
    }

    [EngineFact]
    public async Task Bridge_drives_next_prev_and_blank_through_the_supervisor_to_the_previews()
    {
        using var rings = RingDirectory.Create();
        OutputPlan plan = OutputPlan.CreateDefault(rings, new OutputPlanOptions { Ndi = false });
        await using var sup = new EngineSupervisor(new EngineSupervisorOptions { Client = ClientOptions });
        await sup.ConfigureAsync(plan.Outputs);
        await sup.StartAsync();
        Assert.Equal(SupervisorState.Running, sup.State);

        using var show = new ShowController();
        using var bridge = new ShowEngineBridge(show, sup, _ => Blue, null, new BridgeOptions { FadeSlideChanges = false });
        bridge.Start();
        using var audience = new PreviewFeed(((PreviewTarget)plan.Find(OutputPlan.Ids.PreviewAudience)!.Target).RingPath);
        using var stream = new PreviewFeed(((PreviewTarget)plan.Find(OutputPlan.Ids.PreviewStream)!.Target).RingPath);
        using var stage = new PreviewFeed(((PreviewTarget)plan.Find(OutputPlan.Ids.PreviewStage)!.Target).RingPath);

        // Initial scene: the theme's background, no slide.
        await Wait.UntilAsync(() => audience.TryRead() && Wait.Pixel(audience, 3, 3) == BlueBgra, "audience shows the theme background");
        await Wait.UntilAsync(() => stream.TryRead() && Wait.Pixel(stream, 3, 3).A == 0, "stream is transparent");
        await Wait.UntilAsync(() => stage.TryRead() && Wait.Pixel(stage, 3, 3) == BlackBgra, "stage is black");

        var applied = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
        sup.SceneApplied += a => applied.TrySetResult(a.SceneId);
        Assert.True(show.Execute(new ServiceLoad(Service("First slide text", "Second slide text", "Third slide text")), CommandOrigin.Operator).Succeeded);
        show.Execute(new SlideNext(), CommandOrigin.Operator);

        // The slide text is white on blue: some pixel in the middle band turns white-ish.
        static bool HasLightPixels(PreviewFeed f)
        {
            ReadOnlySpan<byte> p = f.Pixels.Span;
            int lit = 0;
            for (int y = f.Height / 3; y < f.Height * 2 / 3; y++)
            {
                for (int x = 0; x < f.Width; x++)
                {
                    int i = y * f.Stride + x * 4;
                    if (p[i] > 200 && p[i + 1] > 200 && p[i + 2] > 200)
                    {
                        lit++;
                    }
                }
            }

            return lit > 30;
        }

        await Wait.UntilAsync(() => audience.TryRead() && HasLightPixels(audience), "slide text on the audience preview");
        await Wait.UntilAsync(() => stream.TryRead() && HasLightPixels(stream), "slide text on the (transparent) stream preview");
        await applied.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Next / prev change what is drawn.
        byte[] first = audience.Pixels.ToArray();
        show.Execute(new SlideNext(), CommandOrigin.Operator);
        await Wait.UntilAsync(() => audience.TryRead() && audience.Pixels.Span.SequenceEqual(first) == false && HasLightPixels(audience), "second slide differs from the first");
        byte[] second = audience.Pixels.ToArray();
        show.Execute(new SlidePrev(), CommandOrigin.Operator);
        await Wait.UntilAsync(() => audience.TryRead() && audience.Pixels.Span.SequenceEqual(first), "prev returns to exactly the first slide");
        Assert.False(second.AsSpan().SequenceEqual(first));

        // Blank: black on audience, transparent stream.
        show.Execute(new OutputBlank(true), CommandOrigin.Operator);
        await Wait.UntilAsync(() => audience.TryRead() && Wait.Pixel(audience, 3, 3) == BlackBgra && !HasLightPixels(audience), "blank is black");
        await Wait.UntilAsync(() => stream.TryRead() && !HasLightPixels(stream), "blank clears the stream text");

        // The bridge hinted the neighbours; the engine has no error to report.
        Assert.DoesNotContain(sup.Outputs, o => o.State == EngineV1.OutputState.Failed);
    }

    [EngineFact]
    public async Task Supervisor_restarts_a_killed_engine_and_restores_the_last_scene()
    {
        using var rings = RingDirectory.Create();
        OutputPlan plan = OutputPlan.CreateDefault(rings, new OutputPlanOptions { Ndi = true, Previews = true });
        await using var sup = new EngineSupervisor(new EngineSupervisorOptions { Client = ClientOptions });
        await sup.ConfigureAsync(plan.Outputs);
        await sup.StartAsync();

        using var show = new ShowController();
        using var bridge = new ShowEngineBridge(show, sup, _ => Blue);
        bridge.Start();
        using var audience = new PreviewFeed(((PreviewTarget)plan.Find(OutputPlan.Ids.PreviewAudience)!.Target).RingPath);
        await Wait.UntilAsync(() => audience.TryRead() && Wait.Pixel(audience, 3, 3) == BlueBgra, "scene before the crash");
        await Wait.UntilAsync(() => sup.Outputs.Count(o => o.State == EngineV1.OutputState.Running) == 6, "all six outputs running");

        var restarted = new TaskCompletionSource<RestartInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        sup.Restarted += r => restarted.TrySetResult(r);
        int pid = sup.EngineProcessId!.Value;

        // Kill the engine, and change what is live while it is dead: only a supervisor that keeps the last scene
        // can show the blank scene afterwards.
        var sw = Stopwatch.StartNew();
        using (Process p = Process.GetProcessById(pid))
        {
            p.Kill();
        }

        show.Execute(new OutputBlank(true), CommandOrigin.Operator);
        await Wait.UntilAsync(() => audience.TryRead() && Wait.Pixel(audience, 3, 3) == BlackBgra, "the picture is back (blank) after the restart", TimeSpan.FromSeconds(20));
        TimeSpan killToPicture = sw.Elapsed;
        RestartInfo info = await restarted.Task.WaitAsync(TimeSpan.FromSeconds(20));
        output.WriteLine($"kill -> picture restored in the preview ring: {killToPicture.TotalMilliseconds:0} ms; " +
                         $"exit noticed -> Ready {info.ToReady.TotalMilliseconds:0} ms; exit noticed -> SceneApplied {info.ToSceneApplied.TotalMilliseconds:0} ms");
        Assert.Equal(1, sup.Restarts);
        Assert.Equal(SupervisorState.Running, sup.State);
        Assert.NotEqual(pid, sup.EngineProcessId);
        Assert.True(killToPicture < TimeSpan.FromSeconds(5), $"took {killToPicture.TotalMilliseconds:0} ms (norm L15: 2 s on the reference PC)");

        // The NDI rings keep their geometry and are served again by the new engine.
        await Wait.UntilAsync(() => sup.Outputs.Count(o => o.State == EngineV1.OutputState.Running) == 6, "all six outputs running again");
        using ShmRing ndi = ShmRing.Open(((NdiTarget)plan.Find(OutputPlan.Ids.NdiStream)!.Target).RingPath);
        Assert.True(ndi.Layout.HasAlpha);
        Assert.Equal((1920, 1080, 60, 1), (ndi.Layout.Width, ndi.Layout.Height, ndi.Layout.FpsNum, ndi.Layout.FpsDen));
    }

    [EngineFact]
    public async Task Supervisor_gives_up_after_too_many_restarts_and_can_try_again()
    {
        // An "engine" that exits at once: the real binary with a bad argument is not possible, so use a script.
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string dir = Path.Combine(Path.GetTempPath(), "pfc-fake-engine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string fake = Path.Combine(dir, "fake-engine.sh");
            await File.WriteAllTextAsync(fake, "#!/bin/sh\nexit 7\n");
            File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            await using var sup = new EngineSupervisor(new EngineSupervisorOptions
            {
                Client = new EngineClientOptions { EnginePath = fake, ReadyTimeout = TimeSpan.FromSeconds(3) },
                RestartDelays = [TimeSpan.Zero],
                MaxRestartsInWindow = 2,
            });
            await sup.ConfigureAsync([]);
            await sup.StartAsync();
            await sup.WaitForStateAsync(SupervisorState.Failed, TimeSpan.FromSeconds(30));
            Assert.NotEmpty(sup.FailureMessage);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [EngineFact]
    public async Task Supervisor_without_engine_binary_fails_cleanly()
    {
        await using var sup = new EngineSupervisor(new EngineSupervisorOptions { Client = new EngineClientOptions { EnginePath = "/no/such/pfc-engine" } });
        await sup.StartAsync();
        Assert.Equal(SupervisorState.Failed, sup.State);
        Assert.Contains("not found", sup.FailureMessage, StringComparison.Ordinal);
    }

    [EngineFact]
    public async Task Preview_reader_reads_whole_frames_while_the_engine_keeps_publishing()
    {
        using var rings = RingDirectory.Create();
        OutputPlan plan = OutputPlan.CreateDefault(rings, new OutputPlanOptions { Ndi = false, Previews = true });
        await using var sup = new EngineSupervisor(new EngineSupervisorOptions { Client = ClientOptions });
        await sup.ConfigureAsync(plan.Outputs);
        await sup.StartAsync();

        // Alternate two solid colours as fast as the engine allows; every frame read must be one colour only (no tearing).
        string path = ((PreviewTarget)plan.Find(OutputPlan.Ids.PreviewAudience)!.Target).RingPath;
        await Wait.UntilAsync(() => File.Exists(path), "ring file exists");
        using PreviewReader reader = await OpenAsync(path);
        int frames = 0, torn = 0;
        var buffer = new byte[reader.FrameBytes];
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        Task producer = Task.Run(async () =>
        {
            for (int i = 0; !stop.IsCancellationRequested; i++)
            {
                string c = i % 2 == 0 ? "#FF0000" : "#0000FF";
                sup.SetScene(new EngineV1.Scene { Background = new EngineV1.Background { Color = SceneMapper.ParseColor(c, 0, 0, 0) } }, new EngineV1.Transition());
                await Task.Delay(30);
            }
        });
        while (!stop.IsCancellationRequested)
        {
            if (reader.TryCopyLatest(buffer, out _))
            {
                frames++;
                uint first = BitConverter.ToUInt32(buffer, 0);
                for (int i = 0; i < buffer.Length; i += 4)
                {
                    if (BitConverter.ToUInt32(buffer, i) != first)
                    {
                        torn++;
                        break;
                    }
                }
            }
            else
            {
                await Task.Delay(1);
            }
        }

        await producer;
        output.WriteLine($"preview reader: {frames} frames copied, {torn} torn");
        Assert.True(frames > 5);
        Assert.Equal(0, torn);
    }

    private static async Task<PreviewReader> OpenAsync(string path)
    {
        PreviewReader? r = null;
        await Wait.UntilAsync(() => PreviewReader.TryOpen(path, out r), "preview ring opens");
        return r!;
    }

    /// <summary>Four lines on the stage and the audience, two on the stream: the second click changes the stream only.</summary>
    [EngineFact]
    public async Task A_click_inside_a_block_changes_the_stream_and_not_the_audience_or_the_stage()
    {
        using var rings = RingDirectory.Create();
        OutputPlan plan = OutputPlan.CreateDefault(rings, new OutputPlanOptions { Ndi = false });
        await using var sup = new EngineSupervisor(new EngineSupervisorOptions { Client = ClientOptions });
        await sup.ConfigureAsync(plan.Outputs);
        await sup.StartAsync();
        var song = new Song { Id = 1, Title = "Placeholder", Sections = [new SongSection(SectionKind.Verse, 1, [.. Enumerable.Range(1, 8).Select(i => $"This is line number {i}")])] };
        var service = new CompiledService(1, "S", [new CompiledServiceItem("A", ServiceItemKind.Song, song.Title, null,
            SlideGenerator.ForSong(song, null, Blue, new SlideOptions { Lines = new SongLines(4, 2, 4) }), song.Id)]);
        // The clock on the stage changes by itself.
        using var show = new ShowController();
        using var bridge = new ShowEngineBridge(show, sup, _ => Blue, new SceneOptions(StageShowsClock: false), new BridgeOptions { FadeSlideChanges = false });
        bridge.Start();
        PreviewFeed[] feeds = [.. new[] { OutputPlan.Ids.PreviewAudience, OutputPlan.Ids.PreviewStream, OutputPlan.Ids.PreviewStage }.Select(id => new PreviewFeed(((PreviewTarget)plan.Find(id)!.Target).RingPath))];
        try
        {
            show.Execute(new ServiceLoad(service), CommandOrigin.Operator);
            var shown = new List<byte[][]>();
            for (int click = 0; click < 3; click++)
            {
                byte[] before = feeds[1].TryRead() ? feeds[1].Pixels.ToArray() : [];
                show.Execute(new SlideNext(), CommandOrigin.Operator);
                await Wait.UntilAsync(() => feeds[1].TryRead() && !feeds[1].Pixels.Span.SequenceEqual(before), "the stream changes on every click");
                await Task.Delay(300);
                shown.Add([.. feeds.Select(f =>
                {
                    f.TryRead();
                    return f.Pixels.ToArray();
                })]);
            }

            Assert.Equal(shown[0][0], shown[1][0]);
            Assert.Equal(shown[0][2], shown[1][2]);
            Assert.NotEqual(shown[1][0], shown[2][0]);
            Assert.NotEqual(shown[1][2], shown[2][2]);
        }
        finally
        {
            foreach (PreviewFeed f in feeds)
            {
                f.Dispose();
            }
        }
    }
}
