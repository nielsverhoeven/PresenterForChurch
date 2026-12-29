// SPDX-License-Identifier: GPL-3.0-only
using Xunit.Abstractions;

namespace Pfc.Engine.Client.Tests;

/// <summary>Every thread of the pool is taken, as happened on small Windows machines when the engine and the gateways start together.</summary>
public class BusyThreadPoolTests(ITestOutputHelper output)
{
    [EngineFact]
    public async Task The_engine_starts_and_its_log_arrives_while_the_thread_pool_is_full()
    {
        using var release = new ManualResetEventSlim();
        int logged = 0;
        var firstLine = new ManualResetEventSlim();
        var options = new EngineClientOptions
        {
            ReadyTimeout = TimeSpan.FromSeconds(3),
            Log = l =>
            {
                Interlocked.Increment(ref logged);
                firstLine.Set();
                output.WriteLine(l);
            },
        };
        // More than the pool adds in the time of this test, so work that is queued behind these does not run before the release.
        for (int i = 0; i < 2000; i++)
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ => release.Wait(), null);
        }

        Task<EngineClient> start = EngineClient.StartAsync(options);
        // On this thread, because an await would need the pool. Longer than ReadyTimeout: the timeout has fired when the pool is free again.
        bool logCame = firstLine.Wait(TimeSpan.FromSeconds(10));
        Thread.Sleep(TimeSpan.FromSeconds(4));
        release.Set();

        await using EngineClient client = await start;
        Assert.True(logCame);
        Assert.NotEqual(0, logged);
        Assert.Equal(1u, client.Info!.ProtocolVersion);
        Assert.True(await client.PingAsync() < TimeSpan.FromSeconds(5));
    }
}
