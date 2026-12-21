// SPDX-License-Identifier: GPL-3.0-only WITH LicenseRef-PfC-NDI-exception
using System.Runtime.InteropServices;
using Pfc.Interop.Ndi;
using Pfc.Interop.Shm;
using Pfc.NdiGateway;

GatewayOptions opts;
try
{
    opts = GatewayOptions.Parse(args);
}
catch (ArgumentException e)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine(GatewayOptions.Usage);
    return 2;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
if (opts.Seconds > 0)
    cts.CancelAfter(TimeSpan.FromSeconds(opts.Seconds));
void Log(string line) => Console.Error.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {line}");

// Machine-readable state for the launcher (Pfc.Engine.Client.NdiGatewayHost): one line on standard output.
void Status(string state, string message = "")
{
    Console.Out.WriteLine(message.Length == 0 ? $"PFC-STATUS {state}" : $"PFC-STATUS {state} {message.ReplaceLineEndings(" ")}");
    Console.Out.Flush();
}

// The launcher keeps our standard input open; when it dies the pipe closes and we stop.
if (opts.ExitOnStdinEof)
{
    _ = Task.Run(() =>
    {
        try
        {
            var buffer = new byte[256];
            using var stdin = Console.OpenStandardInput();
            while (stdin.Read(buffer, 0, buffer.Length) > 0)
            {
            }
        }
        catch (IOException)
        {
        }

        cts.Cancel();
    });
}

Status("starting");

// 1 ms timer resolution for the polling send loop; the send thread runs above normal.
if (OperatingSystem.IsWindows() && WinMm.TimeBeginPeriod(1) != 0)
    Log("timeBeginPeriod(1) failed; send timing may be coarse.");
Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;

// NIC binding and discovery server: one config dir per gateway, set before the runtime loads.
var config = new NdiConfig(opts.Adapters, opts.Discovery, opts.Groups);
if (!config.IsEmpty && !opts.DryRun)
{
    string dir = opts.ConfigDir ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(opts.Ring)) ?? ".",
        "ndi-config-" + Path.GetFileNameWithoutExtension(opts.Ring));
    config.Apply(dir);
    Log($"NDI_CONFIG_DIR={dir}: {config.ToJson().ReplaceLineEndings(" ")}");
}

NdiRuntime? runtime = null;
IFrameSink sink;
if (opts.DryRun)
{
    sink = new NullSink();
}
else
{
    try
    {
        runtime = NdiRuntime.Load();
    }
    catch (NdiRuntimeMissingException e)
    {
        Log(e.Message);
        Status("runtime-missing", e.Message);
        return 3;
    }
    Log($"NDI runtime {runtime.Version} from {runtime.LibraryPath}");
    sink = new NdiSink(runtime.CreateSender(opts.Name, opts.Groups));
    Log($"NDI source: {sink.SourceName}");
}

Status("running");

var clock = new MonotonicUtcClock();
long totalNew = 0, totalRepeats = 0, totalDropped = 0;
try
{
    while (!cts.IsCancellationRequested)
    {
        ShmRing ring;
        try
        {
            ring = ShmRing.Open(opts.Ring);
        }
        catch (Exception e) when (e is FileNotFoundException or InvalidDataException or IOException)
        {
            Log($"Waiting for ring {opts.Ring}: {e.Message}");
            cts.Token.WaitHandle.WaitOne(500);
            continue;
        }
        using (ring)
        {
            var l = ring.Layout;
            if (l.IsBgra)
            {
                Log("The ring is a BGRA preview ring, not an NDI ring.");
                Status("stopped", "ring is not an NDI ring");
                return 4;
            }
            Log($"Ring {l.Width}x{l.Height} {l.FpsNum}/{l.FpsDen} {(l.HasAlpha ? "UYVA (straight alpha)" : "UYVY")} slots={l.SlotCount}");
            var loop = new SendLoop(ring, sink, clock);
            bool changed;
            try
            {
                changed = loop.Run(TimeSpan.FromSeconds(opts.StatsSeconds), Log, cts.Token);
            }
            finally
            {
                // The NDI runtime may still read the last slot: wait before the ring is unmapped.
                sink.Flush();
                ring.ReleaseAll();
            }
            totalNew += loop.TotalNew;
            totalRepeats += loop.TotalRepeats;
            totalDropped += loop.TotalDropped;
            if (changed)
                Log("Ring header changed (engine restarted with a new geometry); reopening.");
        }
    }
}
finally
{
    sink.Dispose();
    runtime?.Dispose();
    if (OperatingSystem.IsWindows())
        _ = WinMm.TimeEndPeriod(1);
}
Status("stopped");
Log($"Pfc.NdiGateway done: new={totalNew} repeats={totalRepeats} dropped={totalDropped}");
return 0;

internal static partial class WinMm
{
    [LibraryImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    internal static partial uint TimeBeginPeriod(uint ms);

    [LibraryImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    internal static partial uint TimeEndPeriod(uint ms);
}
