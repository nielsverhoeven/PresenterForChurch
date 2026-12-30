// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Engine.Client;

/// <summary>
/// Reads the lines of one output pipe of a child process on a thread of its own. <c>BeginErrorReadLine</c> and
/// <c>BeginOutputReadLine</c> read on the thread pool, and on Windows such a read blocks its pool thread until the child
/// writes something: the engine and three gateways then hold more threads than a small PC has, and everything else
/// that needs the pool (a restart of the engine, too) waits for seconds.
/// </summary>
internal sealed class ChildLines
{
    private readonly Thread _thread;
    private volatile bool _finished;

    private ChildLines(StreamReader reader, string name, Action<string> onLine) =>
        _thread = new Thread(() => Read(reader, onLine)) { IsBackground = true, Name = name };

    /// <summary>Starts reading; <paramref name="onLine"/> is called on the reading thread.</summary>
    public static ChildLines Start(StreamReader reader, string name, Action<string> onLine)
    {
        var lines = new ChildLines(reader, name, onLine);
        lines._thread.Start();
        return lines;
    }

    /// <summary>After the process ended: waits briefly for its last lines. No line is passed on after this.</summary>
    public void Finish()
    {
        _thread.Join(TimeSpan.FromSeconds(1));
        _finished = true;
    }

    private void Read(StreamReader reader, Action<string> onLine)
    {
        try
        {
            using (reader)
            {
                while (reader.ReadLine() is { } line && !_finished)
                {
                    try
                    {
                        onLine(line);
                    }
#pragma warning disable CA1031 // A log handler must not stop the reading: the child would block on a full pipe.
                    catch (Exception)
#pragma warning restore CA1031
                    {
                        // Only this line is lost.
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // The pipe broke with the process.
        }
    }
}
