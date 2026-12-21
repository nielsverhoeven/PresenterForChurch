// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Engine.Client;
using Pfc.Interop.Shm;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Pfc.Engine.Client.Tests;

/// <summary>A fact that is skipped, with a clear message, only when pfc-engine truly cannot be found.</summary>
public sealed class EngineFactAttribute : FactAttribute
{
    public EngineFactAttribute()
    {
        if (BinaryLocator.FindEngine() is null)
        {
            Skip = "pfc-engine was not found. Run 'cargo build --release -p pfc-engine' in src/native or set PFC_ENGINE_BIN.";
        }
    }
}

/// <summary>Needs the engine and the gateway binary.</summary>
public sealed class GatewayFactAttribute : FactAttribute
{
    public GatewayFactAttribute()
    {
        if (BinaryLocator.FindEngine() is null)
        {
            Skip = "pfc-engine was not found. Run 'cargo build --release -p pfc-engine' in src/native or set PFC_ENGINE_BIN.";
        }
        else if (BinaryLocator.FindGateway() is null)
        {
            Skip = "Pfc.NdiGateway was not found next to the tests, in src/dotnet/Pfc.NdiGateway/bin, or via PFC_GATEWAY_BIN.";
        }
    }
}

internal static class Wait
{
    /// <summary>Polls a condition every 10 ms until it holds; fails the test with <paramref name="what"/> after the timeout. No fixed sleeps as synchronisation.</summary>
    public static async Task UntilAsync(Func<bool> condition, string what, TimeSpan? timeout = null)
    {
        TimeSpan limit = timeout ?? TimeSpan.FromSeconds(15);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed < limit)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.Fail($"Timed out after {limit.TotalSeconds:0.#} s waiting for: {what}");
    }

    /// <summary>The first pixel (x, y) of a BGRA frame as B, G, R, A.</summary>
    public static (byte B, byte G, byte R, byte A) Pixel(PreviewFeed feed, int x, int y)
    {
        ReadOnlySpan<byte> p = feed.Pixels.Span;
        int i = y * feed.Stride + x * 4;
        return (p[i], p[i + 1], p[i + 2], p[i + 3]);
    }
}
