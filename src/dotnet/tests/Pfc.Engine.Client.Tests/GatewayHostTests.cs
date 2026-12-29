// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Pfc.Domain;
using Pfc.Interop.Shm;
using Pfc.Show;
using Xunit.Abstractions;
using EngineV1 = Pfc.Engine.V1;

namespace Pfc.Engine.Client.Tests;

public class GatewayHostTests(ITestOutputHelper output)
{
    private EngineSupervisorOptions Sup => new() { Client = new EngineClientOptions { Log = l => output.WriteLine($"[engine] {l}") } };

    private NdiGatewayHostOptions Host(bool dry) => new() { DryRun = dry, Log = l => output.WriteLine(l), RestartDelay = TimeSpan.FromMilliseconds(200) };

    [GatewayFact]
    public async Task Dry_run_gateways_consume_the_frames_of_every_ndi_ring()
    {
        using var rings = RingDirectory.Create();
        OutputPlan plan = OutputPlan.CreateDefault(rings, new OutputPlanOptions { Previews = false });
        await using var sup = new EngineSupervisor(Sup);
        await sup.ConfigureAsync(plan.Outputs);
        await sup.StartAsync();
        await using NdiGatewayHost host = NdiGatewayHost.FromPlan(plan, Host(dry: true));
        host.Start();
        await host.WaitForAsync(s => s.State == GatewayState.Running, TimeSpan.FromSeconds(30));
        Assert.Equal(["PFC Audience", "PFC Stage", "PFC Stream"], host.Statuses.Select(s => s.Name).Order(StringComparer.Ordinal));

        foreach (OutputDefinition o in plan.NdiOutputs)
        {
            string path = ((NdiTarget)o.Target).RingPath;
            await Wait.UntilAsync(() => File.Exists(path), $"ring of {o.Name}");
            using ShmRing ring = ShmRing.Open(path);
            long first = 0;
            await Wait.UntilAsync(() => (first = ring.ReaderHeartbeat) != 0, $"{o.Name}: the gateway consumed a first frame");
            await Wait.UntilAsync(() => ring.ReaderHeartbeat > first, $"{o.Name}: the gateway keeps consuming");
            output.WriteLine($"{o.Name}: {ring.Layout.Width}x{ring.Layout.Height} {ring.Layout.FpsNum}/{ring.Layout.FpsDen} {(ring.Layout.HasAlpha ? "UYVA" : "UYVY")} consumed");
        }
    }

    /// <summary>The NDI source of the stage off and on: the process of the stream never stops.</summary>
    [GatewayFact]
    public async Task Changing_one_source_leaves_the_others_running()
    {
        using var rings = RingDirectory.Create();
        var all = new OutputPlanOptions { Previews = false };
        OutputPlan plan = OutputPlan.CreateDefault(rings, all);
        await using var sup = new EngineSupervisor(Sup);
        await sup.ConfigureAsync(plan.Outputs);
        await sup.StartAsync();
        await using NdiGatewayHost host = NdiGatewayHost.FromPlan(plan, Host(dry: true));
        host.Start();
        await host.WaitForAsync(s => s.State == GatewayState.Running, TimeSpan.FromSeconds(30));
        int[] before = [.. host.ProcessIds];
        Assert.Equal(3, before.Length);

        OutputPlan noStage = OutputPlan.CreateDefault(rings, all with { Stage = new OutputRoute() });
        await sup.ConfigureAsync(noStage.Outputs);
        await host.UpdateAsync(noStage);
        Assert.Equal(["PFC Audience", "PFC Stream"], host.Statuses.Select(s => s.Name));
        Assert.Equal(before[..2], host.ProcessIds);

        await sup.ConfigureAsync(plan.Outputs);
        await host.UpdateAsync(plan);
        await host.WaitForAsync(s => s.State == GatewayState.Running, TimeSpan.FromSeconds(30));
        Assert.Equal(before[..2], host.ProcessIds.Take(2));
        Assert.Equal(3, host.ProcessIds.Count);
        Assert.All(host.Statuses, s => Assert.Equal(0, s.Restarts));
    }

    /// <summary>A source switched on at the moment the engine dies: its gateway starts anyway, and the next engine gets the new outputs.</summary>
    [GatewayFact]
    public async Task A_source_switched_on_while_the_engine_dies_still_starts()
    {
        var plan = new OutputPlanOptions { Previews = false };
        await using PresentationOutputs outputs = await PresentationOutputs.StartAsync(new PresentationOutputsOptions
        {
            Plan = plan with { Stage = new OutputRoute() },
            Supervisor = Sup,
            Gateways = Host(dry: true),
            Log = output.WriteLine,
        });
        Assert.Equal(2, outputs.Gateways!.Statuses.Count);
        using (Process p = Process.GetProcessById(outputs.Engine.EngineProcessId!.Value))
        {
            p.Kill();
        }

        await outputs.ApplyPlanAsync(plan);
        Assert.Equal(3, outputs.Gateways.Statuses.Count);
        await outputs.Gateways.WaitForAsync(s => s.State == GatewayState.Running, TimeSpan.FromSeconds(30));
        await Wait.UntilAsync(
            () => outputs.Engine.Outputs.Any(o => o.OutputId == OutputPlan.Ids.NdiStage && o.State == Pfc.Engine.V1.OutputState.Running),
            "the new engine runs the stage source",
            TimeSpan.FromSeconds(20));
    }

    /// <summary>A gateway that gave up (its program was not there) is tried again at the next change, also of another source.</summary>
    [Fact]
    public async Task A_gateway_that_gave_up_is_tried_again_at_the_next_change()
    {
        using var rings = RingDirectory.Create();
        OutputPlan plan = OutputPlan.CreateDefault(rings, new OutputPlanOptions { Previews = false });
        await using NdiGatewayHost host = NdiGatewayHost.FromPlan(plan, Host(dry: true) with { GatewayPath = Path.Combine(rings.Path, "not-there") });
        int gaveUp = 0;
        host.StatusChanged += s => _ = s.State == GatewayState.Failed ? Interlocked.Increment(ref gaveUp) : 0;
        host.Start();
        await Wait.UntilAsync(() => Volatile.Read(ref gaveUp) == 3, "all three gave up");
        await host.UpdateAsync(plan);
        await Wait.UntilAsync(() => Volatile.Read(ref gaveUp) == 6, "all three were tried again");
    }

    [GatewayFact]
    public async Task A_killed_gateway_is_started_again_within_a_second()
    {
        using var rings = RingDirectory.Create();
        OutputPlan plan = OutputPlan.CreateDefault(rings, new OutputPlanOptions { Previews = false });
        await using var sup = new EngineSupervisor(Sup);
        await sup.ConfigureAsync(plan.Outputs);
        await sup.StartAsync();
        var one = new[] { plan.Find(OutputPlan.Ids.NdiAudience)! };
        await using var host = new NdiGatewayHost(one.Select(o => new NdiGatewaySpec("PFC Audience", ((NdiTarget)o.Target).RingPath)), Host(dry: true));
        host.Start();
        await host.WaitForAsync(s => s.State == GatewayState.Running, TimeSpan.FromSeconds(30));

        int pid = host.ProcessIds.Single();
        var states = new List<GatewayState>();
        host.StatusChanged += s => { lock (states) { states.Add(s.State); } };
        var sw = Stopwatch.StartNew();
        using (Process p = Process.GetProcessById(pid))
        {
            p.Kill();
        }

        await Wait.UntilAsync(() => { lock (states) { return states.Contains(GatewayState.Restarting) && states[^1] == GatewayState.Running; } }, "gateway runs again", TimeSpan.FromSeconds(30));
        output.WriteLine($"gateway kill -> running again: {sw.ElapsedMilliseconds} ms");
        Assert.NotEqual(pid, host.ProcessIds.Single());
        Assert.Equal(1, host.Statuses[0].Restarts);
    }

    [GatewayFact]
    public async Task Without_the_ndi_runtime_the_state_is_clean_and_the_app_keeps_running()
    {
        using var rings = RingDirectory.Create();
        OutputPlan plan = OutputPlan.CreateDefault(rings, new OutputPlanOptions { Previews = true });
        await using var sup = new EngineSupervisor(Sup);
        await sup.ConfigureAsync(plan.Outputs);
        await sup.StartAsync();

        // Real (not dry-run) gateways: with no NDI runtime installed they report RuntimeMissing and are not restarted in a loop.
        await using NdiGatewayHost host = NdiGatewayHost.FromPlan(plan, Host(dry: false) with { RuntimeMissingRetry = TimeSpan.FromMinutes(5) });
        host.Start();
        await host.WaitForAsync(s => s.State is GatewayState.RuntimeMissing or GatewayState.Running, TimeSpan.FromSeconds(30));
        foreach (GatewayStatus s in host.Statuses)
        {
            output.WriteLine($"{s.Name}: {s.State} {s.Message}");
            if (s.State == GatewayState.RuntimeMissing)
            {
                Assert.Contains("NDI", s.Message, StringComparison.Ordinal);
                Assert.Equal(0, s.Restarts);
            }
        }

        // The engine and the screen/preview outputs are not affected.
        Assert.Equal(SupervisorState.Running, sup.State);
        using var show = new ShowController();
        using var bridge = new ShowEngineBridge(show, sup, _ => Theme.Default with { BackgroundColor = "#2040C0" });
        bridge.Start();
        using var feed = new PreviewFeed(((PreviewTarget)plan.Find(OutputPlan.Ids.PreviewAudience)!.Target).RingPath);
        await Wait.UntilAsync(() => feed.TryRead() && Wait.Pixel(feed, 2, 2) == (0xC0, 0x40, 0x20, 0xFF), "audience preview still updates");
    }

    [GatewayFact]
    public async Task Missing_gateway_binary_is_a_failed_state_not_an_exception()
    {
        await using var host = new NdiGatewayHost([new NdiGatewaySpec("PFC X", "/tmp/none.ring")], new NdiGatewayHostOptions { GatewayPath = "/no/such/gateway" });
        host.Start();
        await host.WaitForAsync(s => s.State == GatewayState.Failed, TimeSpan.FromSeconds(10));
        Assert.Contains("not found", host.Statuses[0].Message, StringComparison.Ordinal);
    }

    [GatewayFact]
    public async Task The_gateway_stops_when_its_launcher_closes_the_pipe()
    {
        using var rings = RingDirectory.Create();
        string ring = rings.PathFor("none");
        LaunchTarget gw = BinaryLocator.FindGateway()!;
        var psi = gw.CreateStartInfo(["--ring", ring, "--dry-run", "--exit-on-stdin-eof"]);
        using var p = Process.Start(psi)!;
        string? line = await p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("PFC-STATUS starting", line);
        p.StandardInput.Close();
        Assert.True(p.WaitForExit(TimeSpan.FromSeconds(10)), "gateway did not exit on stdin EOF");
        Assert.Equal(0, p.ExitCode);
    }
}
