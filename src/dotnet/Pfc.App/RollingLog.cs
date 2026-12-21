// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;

namespace Pfc.App;

/// <summary>
/// A plain-text log file per run in the application data folder (<c>PresenterForChurch/logs/</c>), the last few runs kept.
/// The desktop app is a Windows GUI program without a console, so engine and gateway stderr, trace output and unhandled
/// exceptions all end up here. Thread-safe; every line is flushed, so a crash loses nothing; it never throws (a log that
/// cannot be written must not stop a service).
/// </summary>
public sealed class RollingLog : IDisposable
{
    /// <summary>Files kept by default (this run included).</summary>
    public const int DefaultKeep = 10;

    private const long MaxBytes = 20 * 1024 * 1024;
    private readonly object _gate = new();
    private readonly TimeProvider _time;
    private StreamWriter? _writer;
    private long _written;
    private bool _truncated;

    /// <summary>Opens a new log file in <paramref name="directory"/> and deletes the oldest files beyond <paramref name="keep"/>.</summary>
    public RollingLog(string directory, int keep = DefaultKeep, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        Directory = directory;
        try
        {
            System.IO.Directory.CreateDirectory(directory);
            Prune(directory, Math.Max(1, keep) - 1);
            CurrentFile = Path.Combine(directory, string.Create(CultureInfo.InvariantCulture, $"pfc-{_time.GetLocalNow():yyyyMMdd-HHmmss}-{Environment.ProcessId}.log"));
            _writer = new StreamWriter(new FileStream(CurrentFile, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), new UTF8Encoding(false)) { AutoFlush = true };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _writer = null;
            CurrentFile ??= string.Empty;
        }
    }

    /// <summary>The default folder: <c>&lt;ApplicationData&gt;/PresenterForChurch/logs</c>.</summary>
    public static string DefaultDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PresenterForChurch", "logs");

    /// <summary>The folder of the log files.</summary>
    public string Directory { get; }

    /// <summary>The file of this run; empty when no file could be created.</summary>
    public string CurrentFile { get; } = string.Empty;

    /// <summary>The files in the folder, newest first.</summary>
    public static IReadOnlyList<string> Files(string directory)
    {
        try
        {
            return new DirectoryInfo(directory).EnumerateFiles("pfc-*.log")
                .OrderByDescending(f => f.Name, StringComparer.Ordinal)
                .Select(f => f.FullName)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Appends a line with a timestamp. Lines of a file that grew past 20 MB are dropped (one note is written).</summary>
    public void Write(string line)
    {
        lock (_gate)
        {
            if (_writer is null)
            {
                return;
            }

            try
            {
                if (_written > MaxBytes)
                {
                    if (!_truncated)
                    {
                        _truncated = true;
                        _writer.WriteLine($"{Stamp()} [log] size limit reached; further lines of this run are dropped");
                    }

                    return;
                }

                string text = $"{Stamp()} {line}";
                _writer.WriteLine(text);
                _written += text.Length + 1;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                _writer = null;
            }
        }
    }

    /// <summary>Writes an exception with its stack.</summary>
    public void Write(string what, Exception exception) => Write($"{what}: {exception}");

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    private string Stamp() => _time.GetLocalNow().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

    private static void Prune(string directory, int keepOthers)
    {
        IReadOnlyList<string> files = Files(directory);
        foreach (string old in files.Skip(keepOthers))
        {
            try
            {
                File.Delete(old);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // In use by another instance: leave it.
            }
        }
    }
}
