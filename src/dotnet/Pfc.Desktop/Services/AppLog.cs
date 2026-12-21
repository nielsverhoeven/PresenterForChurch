// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Pfc.App;

namespace Pfc.Desktop.Services;

/// <summary>
/// The process-wide log file (<see cref="RollingLog"/>). The Windows build is a GUI program without a console, so everything that
/// would go to the console (trace output, engine and gateway stderr, unhandled exceptions) goes here. Started first thing in
/// <c>Main</c>; the Settings screen shows the folder.
/// </summary>
public static class AppLog
{
    private static RollingLog? s_log;
    private static TraceListener? s_listener;

    /// <summary>The log of this run (a no-op log when <see cref="Start"/> was not called).</summary>
    public static RollingLog Current => s_log ??= new RollingLog(RollingLog.DefaultDirectory);

    /// <summary>The folder with the log files.</summary>
    public static string Directory => Current.Directory;

    /// <summary>Opens the log, routes <see cref="Trace"/> and unhandled exceptions to it.</summary>
    public static void Start()
    {
        RollingLog log = Current;
        if (s_listener is null)
        {
            s_listener = new LogListener(log);
            Trace.Listeners.Add(s_listener);
            AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Write("unhandled exception" + (e.IsTerminating ? " (fatal)" : string.Empty), e.ExceptionObject as Exception ?? new InvalidOperationException(e.ExceptionObject?.ToString()));
            TaskScheduler.UnobservedTaskException += (_, e) => log.Write("unobserved task exception", e.Exception);
        }

        log.Write($"Presenter for Church {typeof(AppLog).Assembly.GetName().Version} on {Environment.OSVersion} ({System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier}), pid {Environment.ProcessId}");
    }

    /// <summary>One line into the log (also usable as the <c>Log</c> callback of the application).</summary>
    public static void Write(string line) => Current.Write(line);

    /// <summary>Opens the log folder in the file manager; false when that failed (the path is shown anyway).</summary>
    public static bool OpenFolder()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            string opener = OperatingSystem.IsWindows() ? "explorer.exe" : OperatingSystem.IsMacOS() ? "open" : "xdg-open";
            using Process? p = Process.Start(new ProcessStartInfo(opener, "\"" + Directory + "\"") { UseShellExecute = false });
            return p is not null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// True for UI framework messages that are no faults: a binding whose source object does not exist at that
    /// moment (a closed prompt, no arrangement selected) reports "Value is null" on every refresh, which would bury
    /// the lines that matter.
    /// </summary>
    internal static bool IsNoise(string message) =>
        message.StartsWith("[Binding]", StringComparison.Ordinal) && message.Contains("Value is null", StringComparison.Ordinal);

    private sealed class LogListener(RollingLog log) : TraceListener
    {
        public override void Write(string? message)
        {
            if (!string.IsNullOrEmpty(message) && !IsNoise(message))
            {
                log.Write(message);
            }
        }

        public override void WriteLine(string? message) => Write(message);
    }
}
