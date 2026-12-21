// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Xunit.Abstractions;
using EngineV1 = Pfc.Engine.V1;

namespace Pfc.Engine.Client.Tests;

/// <summary>The supervisor notices a hung engine, recovers from Failed by itself, and restarts on request.</summary>
public class SupervisorWatchdogTests(ITestOutputHelper output)
{
    private EngineClientOptions ClientOptions => new() { Log = l => output.WriteLine($"[engine] {l}") };

    private static void Signal(int pid, string signal)
    {
        using Process p = Process.Start(new ProcessStartInfo("kill", $"-{signal} {pid}") { UseShellExecute = false })!;
        p.WaitForExit();
    }

    [EngineFact]
    public async Task A_hung_engine_is_killed_and_replaced_within_a_few_seconds()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var rings = RingDirectory.Create();
        OutputPlan plan = OutputPlan.CreateDefault(rings, new OutputPlanOptions { Ndi = false });
        await using var sup = new EngineSupervisor(new EngineSupervisorOptions { Client = ClientOptions });
        await sup.ConfigureAsync(plan.Outputs);
        await sup.StartAsync();
        await sup.WaitForStateAsync(SupervisorState.Running, TimeSpan.FromSeconds(10));
        int pid = sup.EngineProcessId!.Value;
        await Wait.UntilAsync(() => sup.Outputs.All(o => o.State == EngineV1.OutputState.Running), "previews running");

        Signal(pid, "STOP"); // the process lives, but answers nothing
        var sw = Stopwatch.StartNew();
        await Wait.UntilAsync(() => sup.Restarts >= 1 && sup.State == SupervisorState.Running && sup.EngineProcessId is { } now && now != pid, "a new engine after the hang", TimeSpan.FromSeconds(15));
        output.WriteLine($"hang -> new engine running: {sw.Elapsed.TotalMilliseconds:0} ms");
        Assert.True(sw.Elapsed > TimeSpan.FromSeconds(2), "not before the 2.5 s silence");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(8));
        Assert.Equal(1, sup.Restarts);
        TimeSpan rtt = await sup.PingAsync();
        Assert.True(rtt < TimeSpan.FromSeconds(2));
        Assert.False(Directory.Exists(Path.Combine("/proc", pid.ToString())), "the hung engine is gone");
    }

    [EngineFact]
    public async Task A_healthy_engine_is_never_killed_by_the_watchdog()
    {
        await using var sup = new EngineSupervisor(new EngineSupervisorOptions
        {
            Client = ClientOptions,
            PingInterval = TimeSpan.FromMilliseconds(100),
            HangTimeout = TimeSpan.FromMilliseconds(1500),
        });
        await sup.ConfigureAsync([]);
        await sup.StartAsync();
        int pid = sup.EngineProcessId!.Value;
        await Task.Delay(TimeSpan.FromSeconds(4));
        Assert.Equal(0, sup.Restarts);
        Assert.Equal(pid, sup.EngineProcessId);
    }

    [EngineFact]
    public async Task After_the_restart_budget_is_used_up_the_supervisor_keeps_trying_by_itself()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string dir = Path.Combine(Path.GetTempPath(), "pfc-flaky-engine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // An "engine" that fails to start as long as a marker file exists, and is the real one afterwards.
            string marker = Path.Combine(dir, "broken");
            await File.WriteAllTextAsync(marker, "x");
            string real = BinaryLocator.FindEngine()!.FileName;
            string fake = Path.Combine(dir, "flaky-engine.sh");
            await File.WriteAllTextAsync(fake, $"#!/bin/sh\n[ -e '{marker}' ] && exit 9\nexec '{real}' \"$@\"\n");
            File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            await using var sup = new EngineSupervisor(new EngineSupervisorOptions
            {
                Client = ClientOptions with { EnginePath = fake, ReadyTimeout = TimeSpan.FromSeconds(5) },
                RestartDelays = [TimeSpan.Zero],
                MaxRestartsInWindow = 2,
                SlowRetryInterval = TimeSpan.FromMilliseconds(400),
            });
            await sup.ConfigureAsync([]);
            await sup.StartAsync();
            await sup.WaitForStateAsync(SupervisorState.Failed, TimeSpan.FromSeconds(30));

            File.Delete(marker); // the cause is gone; nobody presses a button
            await sup.WaitForStateAsync(SupervisorState.Running, TimeSpan.FromSeconds(30));
            Assert.NotNull(sup.EngineProcessId);
            Assert.True((await sup.PingAsync()) < TimeSpan.FromSeconds(2));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [EngineFact]
    public async Task Restart_now_replaces_a_running_engine_without_counting_as_a_crash_and_resends_the_scene()
    {
        using var rings = RingDirectory.Create();
        OutputPlan plan = OutputPlan.CreateDefault(rings, new OutputPlanOptions { Ndi = false });
        await using var sup = new EngineSupervisor(new EngineSupervisorOptions { Client = ClientOptions });
        await sup.ConfigureAsync(plan.Outputs);
        await sup.StartAsync();
        sup.SetScene(new EngineV1.Scene { Background = new EngineV1.Background { Color = SceneMapper.ParseColor("#2040C0", 0, 0, 0) } }, new EngineV1.Transition());
        int pid = sup.EngineProcessId!.Value;
        using var feed = new PreviewFeed(((PreviewTarget)plan.Find(OutputPlan.Ids.PreviewAudience)!.Target).RingPath);
        await Wait.UntilAsync(() => feed.TryRead() && Wait.Pixel(feed, 3, 3) == (0xC0, 0x40, 0x20, 0xFF), "scene shown");

        sup.RestartNow();
        await Wait.UntilAsync(() => sup.EngineProcessId is { } p && p != pid && sup.State == SupervisorState.Running, "a new engine on request", TimeSpan.FromSeconds(15));
        Assert.Equal(0, sup.Restarts);
        await Wait.UntilAsync(() => sup.Outputs.All(o => o.State == EngineV1.OutputState.Running), "outputs running again");
    }

    [EngineFact]
    public async Task The_engine_reports_its_monitors_to_the_supervisor()
    {
        await using var sup = new EngineSupervisor(new EngineSupervisorOptions { Client = ClientOptions });
        await sup.ConfigureAsync([]);
        await sup.StartAsync();
        await Wait.UntilAsync(() => sup.Monitors is not null, "Monitors after Ready");
        int reports = 0;
        sup.MonitorsChanged += _ => Interlocked.Increment(ref reports);
        sup.RequestMonitors();
        await Wait.UntilAsync(() => Volatile.Read(ref reports) >= 1, "Monitors on request");
    }
}
