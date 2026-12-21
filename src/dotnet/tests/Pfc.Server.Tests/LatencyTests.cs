// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Pfc.Contracts;
using Pfc.Show;
using Xunit.Abstractions;

namespace Pfc.Server.Tests;

/// <summary>B09 AC2: the command path through the controller stays fast with five remotes connected.</summary>
public sealed class LatencyTests(ITestOutputHelper output)
{
    private static double Percentile(double[] sortedMs, double p) => sortedMs[(int)Math.Min(sortedMs.Length - 1, Math.Ceiling(p * sortedMs.Length) - 1)];

    [Fact]
    public async Task Command_to_state_change_p99_is_well_under_5_ms_with_five_clients_connected()
    {
        await using var f = await ServerFixture.StartAsync();
        var sockets = new List<TestSocket>();
        try
        {
            for (int i = 0; i < 5; i++)
            {
                sockets.Add(await f.ConnectAsync(await f.PairAsync("Phone " + i)));
            }

            // Time from issuing the command to the state change handlers (including the server's) having returned.
            var handlerDone = new long[1];
            f.Show.StateChanged += _ => handlerDone[0] = Stopwatch.GetTimestamp();
            const int warmup = 500;
            const int runs = 5000;
            var samples = new double[runs];
            for (int i = 0; i < warmup + runs; i++)
            {
                long t0 = Stopwatch.GetTimestamp();
                f.Show.Execute(new OutputBlank(i % 2 == 0), CommandOrigin.Remote("latency"));
                long t1 = handlerDone[0];
                if (i >= warmup)
                {
                    samples[i - warmup] = Stopwatch.GetElapsedTime(t0, t1).TotalMilliseconds;
                }
            }

            Array.Sort(samples);
            output.WriteLine($"command -> state change, {runs} runs, 5 clients connected: p50={Percentile(samples, 0.50):F4} ms p99={Percentile(samples, 0.99):F4} ms max={samples[^1]:F4} ms");
            Assert.True(Percentile(samples, 0.99) < 5.0, $"p99 {Percentile(samples, 0.99)} ms");
        }
        finally
        {
            foreach (TestSocket s in sockets)
            {
                await s.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task Websocket_round_trip_is_reported_for_information()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        await using TestSocket s = await f.ConnectAsync(p);
        const int runs = 500;
        var samples = new double[runs];
        for (int i = 0; i < runs + 50; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            ResultMessage r = await s.CommandAsync(Commands.Blank("rt-" + i, i % 2 == 0));
            if (i >= 50)
            {
                samples[i - 50] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            }

            Assert.Equal(ResultStatus.Ok, r.Status);
        }

        Array.Sort(samples);
        output.WriteLine($"remote round trip (loopback, TLS, command -> result), {runs} runs: p50={Percentile(samples, 0.50):F3} ms p99={Percentile(samples, 0.99):F3} ms");
        Assert.True(Percentile(samples, 0.50) < 50, "median round trip on loopback");
    }
}
