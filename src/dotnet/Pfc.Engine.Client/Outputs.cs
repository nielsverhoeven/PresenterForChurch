// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Engine.V1;

namespace Pfc.Engine.Client;

/// <summary>Which layers an output shows (design 03-outputs-and-ndi.md).</summary>
public enum OutputProfile { Audience, Stream, Stage }

/// <summary>A rational frame rate, for example 60/1 or 60000/1001.</summary>
public readonly record struct FrameRate(uint Num, uint Den = 1)
{
    /// <summary>60 fps.</summary>
    public static FrameRate Fps60 => new(60);

    /// <summary>30 fps.</summary>
    public static FrameRate Fps30 => new(30);

    /// <summary>10 fps (preview).</summary>
    public static FrameRate Fps10 => new(10);

    /// <summary>The rate as a number.</summary>
    public double AsDouble => Den == 0 ? 0 : (double)Num / Den;

    /// <inheritdoc />
    public override string ToString() => $"{Num}/{Den}";
}

/// <summary>Where an output goes.</summary>
public abstract record OutputTarget;

/// <summary>A monitor's rectangle in the virtual desktop, in physical pixels.</summary>
public readonly record struct MonitorRect(int X, int Y, int Width, int Height);

/// <summary>
/// The set of monitors that was connected when the operator chose the monitor of an output, as text: the rectangles
/// <c>x,y,width,height</c> joined with <c>;</c>, sorted. The chosen monitor only counts while all of these monitors are
/// still connected at their place (one that was added since does not matter): that is what keeps the audience picture off the operator's screen when that screen takes over the place
/// (and, on some systems, the name) of an unplugged monitor.
/// </summary>
public static class MonitorLayout
{
    /// <summary>The text for a set of monitors (any order in, sorted out).</summary>
    public static string Format(IEnumerable<MonitorRect> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        return string.Join(';', monitors
            .OrderBy(r => r.X).ThenBy(r => r.Y).ThenBy(r => r.Width).ThenBy(r => r.Height)
            .Select(r => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{r.X},{r.Y},{r.Width},{r.Height}")));
    }

    /// <summary>Whether every monitor of <paramref name="then"/> is among <paramref name="now"/> (the engine's rule, <c>same_layout</c>).</summary>
    public static bool StillThere(IEnumerable<MonitorRect> now, IEnumerable<MonitorRect> then)
    {
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(then);
        List<MonitorRect> left = [.. now];
        return then.All(left.Remove);
    }

    /// <summary>Reads the text. False when any part of it is not a rectangle; empty text is an empty set.</summary>
    public static bool TryParse(string? text, out IReadOnlyList<MonitorRect> monitors)
    {
        var list = new List<MonitorRect>();
        monitors = list;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        foreach (string part in text.Split(';'))
        {
            string[] n = part.Split(',');
            System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
            if (n.Length != 4
                || !int.TryParse(n[0], System.Globalization.NumberStyles.AllowLeadingSign, inv, out int x)
                || !int.TryParse(n[1], System.Globalization.NumberStyles.AllowLeadingSign, inv, out int y)
                || !int.TryParse(n[2], System.Globalization.NumberStyles.None, inv, out int w)
                || !int.TryParse(n[3], System.Globalization.NumberStyles.None, inv, out int h)
                || w <= 0 || h <= 0)
            {
                monitors = [];
                return false;
            }

            list.Add(new MonitorRect(x, y, w, h));
        }

        return true;
    }
}

/// <summary>A screen window.</summary>
/// <param name="MonitorIndex">Index into the engine's monitor list (0 = first); only used when no <paramref name="Rect"/> is given.</param>
/// <param name="Fullscreen">Borderless fullscreen on that monitor.</param>
/// <param name="Windowed">A normal resizable window (debugging); wins over <paramref name="Fullscreen"/>.</param>
/// <param name="Rect">Position and size of the monitor the operator chose. When given, it identifies the monitor (with <paramref name="MonitorName"/>): the engine never falls back to the index or to another monitor.</param>
/// <param name="MonitorName">The system's name of that monitor, as the engine reported it. With a rectangle given, the monitor must have this name as well; null or empty leaves the rectangle to decide alone.</param>
/// <param name="Layout">The set of monitors at the moment of choosing (<see cref="MonitorLayout"/>). With a rectangle given, the monitor only counts while all of these are still connected; null or empty: no such condition.</param>
public sealed record ScreenTarget(int MonitorIndex = 0, bool Fullscreen = true, bool Windowed = false, MonitorRect? Rect = null, string? MonitorName = null, string? Layout = null) : OutputTarget;

/// <summary>An NDI source: a shared-memory ring for a <c>Pfc.NdiGateway</c>.</summary>
/// <param name="SourceName">NDI source name, for example "PFC Audience".</param>
/// <param name="Alpha">UYVA (with alpha) instead of UYVY.</param>
/// <param name="RingPath">Ring file; filled in by <see cref="OutputPlan"/>.</param>
public sealed record NdiTarget(string SourceName, bool Alpha, string RingPath) : OutputTarget;

/// <summary>A small BGRA ring for the operator UI.</summary>
/// <param name="RingPath">Ring file; filled in by <see cref="OutputPlan"/>.</param>
public sealed record PreviewTarget(string RingPath) : OutputTarget;

/// <summary>One output of the engine.</summary>
/// <param name="Id">Stable id, used in status reports.</param>
/// <param name="Name">Display name.</param>
/// <param name="Profile">Which layers it shows.</param>
/// <param name="Width">Pixels (even for NDI).</param>
/// <param name="Height">Pixels.</param>
/// <param name="Fps">Frame rate.</param>
/// <param name="Target">Where the frames go.</param>
public sealed record OutputDefinition(string Id, string Name, OutputProfile Profile, int Width, int Height, FrameRate Fps, OutputTarget Target)
{
    /// <summary>The kind of the target, for UI code.</summary>
    public string Kind => Target switch { ScreenTarget => "screen", NdiTarget => "ndi", PreviewTarget => "preview", _ => "unknown" };

    /// <summary>The protocol message for this output.</summary>
    public Output ToProto()
    {
        var o = new Output
        {
            Id = Id,
            Profile = Profile switch
            {
                OutputProfile.Stream => V1.Profile.Stream,
                OutputProfile.Stage => V1.Profile.Stage,
                _ => V1.Profile.Audience,
            },
            Width = (uint)Width,
            Height = (uint)Height,
            Fps = new Rational { Num = Fps.Num, Den = Fps.Den },
        };
        switch (Target)
        {
            case ScreenTarget s:
                o.Display = new Display { MonitorIndex = s.MonitorIndex, Fullscreen = s.Fullscreen, WindowedDebug = s.Windowed };
                if (s.Rect is { } r)
                {
                    o.Display.MonitorRect = new V1.MonitorRect { X = r.X, Y = r.Y, Width = (uint)r.Width, Height = (uint)r.Height };
                    o.Display.MonitorName = s.MonitorName ?? string.Empty;
                    if (!MonitorLayout.TryParse(s.Layout, out IReadOnlyList<MonitorRect> layout))
                    {
                        // Never "no condition" for a text that cannot be read: that would widen the choice.
                        throw new InvalidOperationException("The stored set of monitors cannot be read.");
                    }

                    o.Display.MonitorLayout.AddRange(layout.Select(l => new V1.MonitorRect { X = l.X, Y = l.Y, Width = (uint)l.Width, Height = (uint)l.Height }));
                }


                break;
            case NdiTarget n:
                o.NdiRing = new NdiRing { Path = n.RingPath, Alpha = n.Alpha };
                break;
            case PreviewTarget p:
                o.PreviewRing = new PreviewRing { Path = p.RingPath };
                break;
            default:
                throw new InvalidOperationException("Unknown output target.");
        }

        return o;
    }
}

/// <summary>
/// Where one of the three outputs goes: a window on a local screen (HDMI, DisplayPort, ...), an NDI source, both or neither.
/// </summary>
/// <param name="Screen">The window, or null for none.</param>
/// <param name="NdiName">The NDI source name, or null for no NDI source.</param>
public sealed record OutputRoute(ScreenTarget? Screen = null, string? NdiName = null);

/// <summary>Options of <see cref="OutputPlan.CreateDefault"/>.</summary>
public sealed record OutputPlanOptions
{
    /// <summary>Where the audience output goes.</summary>
    public OutputRoute Audience { get; init; } = new(NdiName: "PFC Audience");

    /// <summary>Where the stream output goes: over NDI with alpha, on a screen on black.</summary>
    public OutputRoute Stream { get; init; } = new(NdiName: "PFC Stream");

    /// <summary>Where the stage output goes.</summary>
    public OutputRoute Stage { get; init; } = new(NdiName: "PFC Stage");

    /// <summary>False leaves out every NDI source.</summary>
    public bool Ndi { get; init; } = true;

    /// <summary>Add the three small preview rings.</summary>
    public bool Previews { get; init; } = true;

    /// <summary>Width of the preview rings (even).</summary>
    public int PreviewWidth { get; init; } = 480;

    /// <summary>Height of the preview rings.</summary>
    public int PreviewHeight { get; init; } = 270;
}

/// <summary>The set of outputs the host runs, with the ring files in a per-run folder.</summary>
public sealed class OutputPlan
{
    /// <summary>Output ids of the default plan.</summary>
    public static class Ids
    {
        /// <summary>Audience window.</summary>
        public const string AudienceScreen = "screen-audience";

        /// <summary>Stream window.</summary>
        public const string StreamScreen = "screen-stream";

        /// <summary>Stage window.</summary>
        public const string StageScreen = "screen-stage";

        /// <summary>NDI audience source.</summary>
        public const string NdiAudience = "ndi-audience";

        /// <summary>NDI stream source.</summary>
        public const string NdiStream = "ndi-stream";

        /// <summary>NDI stage source.</summary>
        public const string NdiStage = "ndi-stage";

        /// <summary>Audience preview ring.</summary>
        public const string PreviewAudience = "preview-audience";

        /// <summary>Stream preview ring.</summary>
        public const string PreviewStream = "preview-stream";

        /// <summary>Stage preview ring.</summary>
        public const string PreviewStage = "preview-stage";

        /// <summary>The output whose window has this id, or null when it is not a window.</summary>
        public static OutputProfile? ProfileOfScreen(string id) => id switch
        {
            AudienceScreen => OutputProfile.Audience,
            StreamScreen => OutputProfile.Stream,
            StageScreen => OutputProfile.Stage,
            _ => null,
        };
    }

    private OutputPlan(IReadOnlyList<OutputDefinition> outputs) => Outputs = outputs;

    /// <summary>All outputs.</summary>
    public IReadOnlyList<OutputDefinition> Outputs { get; }

    /// <summary>The outputs that need a gateway.</summary>
    public IEnumerable<OutputDefinition> NdiOutputs => Outputs.Where(o => o.Target is NdiTarget);

    /// <summary>The preview outputs.</summary>
    public IEnumerable<OutputDefinition> PreviewOutputs => Outputs.Where(o => o.Target is PreviewTarget);

    /// <summary>Finds an output by id; null when absent.</summary>
    public OutputDefinition? Find(string id) => Outputs.FirstOrDefault(o => o.Id == id);

    /// <summary>Creates a plan from explicit outputs.</summary>
    public static OutputPlan Create(IEnumerable<OutputDefinition> outputs)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        var list = outputs.ToList();
        var dup = list.GroupBy(o => o.Id).FirstOrDefault(g => g.Count() > 1);
        if (dup is not null)
        {
            throw new ArgumentException($"Duplicate output id '{dup.Key}'.", nameof(outputs));
        }

        return new OutputPlan(list);
    }

    /// <summary>
    /// The three outputs (design 03), each on a screen, over NDI, both or neither; plus three preview rings. NDI: Audience
    /// 1080p30 UYVY, Stream 1080p60 UYVA, Stage 1080p30 UYVY. Ring files are created in <paramref name="rings"/>.
    /// The audience window comes first, so that it gets the monitor when two outputs name the same one (the engine
    /// refuses the second).
    /// </summary>
    public static OutputPlan CreateDefault(RingDirectory rings, OutputPlanOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(rings);
        options ??= new OutputPlanOptions();
        var list = new List<OutputDefinition>();
        void Screen(string id, string name, OutputProfile profile, OutputRoute route)
        {
            if (route.Screen is { } screen)
            {
                list.Add(new OutputDefinition(id, name, profile, 1920, 1080, FrameRate.Fps60, screen));
            }
        }

        void Ndi(string id, OutputProfile profile, FrameRate fps, OutputRoute route)
        {
            if (options.Ndi && route.NdiName is { } name)
            {
                list.Add(new OutputDefinition(id, name, profile, 1920, 1080, fps, new NdiTarget(name, Alpha: profile == OutputProfile.Stream, rings.PathFor(id))));
            }
        }

        Screen(Ids.AudienceScreen, "Audience screen", OutputProfile.Audience, options.Audience);
        Screen(Ids.StreamScreen, "Stream screen", OutputProfile.Stream, options.Stream);
        Screen(Ids.StageScreen, "Stage screen", OutputProfile.Stage, options.Stage);
        Ndi(Ids.NdiAudience, OutputProfile.Audience, FrameRate.Fps30, options.Audience);
        Ndi(Ids.NdiStream, OutputProfile.Stream, FrameRate.Fps60, options.Stream);
        Ndi(Ids.NdiStage, OutputProfile.Stage, FrameRate.Fps30, options.Stage);

        if (options.Previews)
        {
            list.Add(new OutputDefinition(Ids.PreviewAudience, "Audience preview", OutputProfile.Audience, options.PreviewWidth, options.PreviewHeight, FrameRate.Fps10,
                new PreviewTarget(rings.PathFor(Ids.PreviewAudience))));
            list.Add(new OutputDefinition(Ids.PreviewStream, "Stream preview", OutputProfile.Stream, options.PreviewWidth, options.PreviewHeight, FrameRate.Fps10,
                new PreviewTarget(rings.PathFor(Ids.PreviewStream))));
            list.Add(new OutputDefinition(Ids.PreviewStage, "Stage preview", OutputProfile.Stage, options.PreviewWidth, options.PreviewHeight, FrameRate.Fps10,
                new PreviewTarget(rings.PathFor(Ids.PreviewStage))));
        }

        return Create(list);
    }
}

/// <summary>
/// A per-run folder for ring files. Rings are small sparse files that live as long as the app runs; the folder is
/// removed on dispose (best effort: on Windows a file that a process still maps cannot be deleted).
/// </summary>
public sealed class RingDirectory : IDisposable
{
    private RingDirectory(string path) => Path = path;

    /// <summary>The folder.</summary>
    public string Path { get; }

    /// <summary>
    /// Creates a unique folder. Default location: <c>/dev/shm</c> on Linux when present (memory only), else the
    /// user's temporary folder (on Windows the engine marks the files temporary so the pages stay in memory).
    /// </summary>
    public static RingDirectory Create(string? parent = null)
    {
        parent ??= OperatingSystem.IsLinux() && Directory.Exists("/dev/shm") ? "/dev/shm" : System.IO.Path.GetTempPath();
        CleanStale(parent);
        string path = System.IO.Path.Combine(parent, FolderNameFor(Environment.ProcessId));
        Directory.CreateDirectory(path);
        return new RingDirectory(path);
    }

    /// <summary>A new folder name for a running process: <c>pfc-&lt;pid&gt;-&lt;start&gt;-&lt;guid&gt;</c> (start 0 when it cannot be read).</summary>
    internal static string FolderNameFor(int pid)
    {
        string start = ProcessStart(pid) is { Known: true } owner ? owner.Token.ToString("x", System.Globalization.CultureInfo.InvariantCulture) : "0";
        return $"pfc-{pid.ToString(System.Globalization.CultureInfo.InvariantCulture)}-{start}-{Guid.NewGuid():N}";
    }

    /// <summary>
    /// Deletes ring folders (31–35 MB each) that a crashed run left behind. A folder is named
    /// <c>pfc-&lt;pid&gt;-&lt;start&gt;-&lt;guid&gt;</c>, where <c>start</c> is the moment its process started as the operating
    /// system records it. It is stale when no process with that pid exists, or when the process with that pid started at
    /// another moment (the pid was reused). The name of the process plays no part: the owner may be the app, the headless
    /// host or a test runner, and several of them may run side by side. A process that may not be inspected keeps its
    /// folder. Errors are ignored (on Windows a file that is still mapped cannot be deleted).
    /// </summary>
    /// <returns>The number of folders removed.</returns>
    public static int CleanStale(string parent)
    {
        int removed = 0;
        try
        {
            foreach (string dir in Directory.EnumerateDirectories(parent, "pfc-*"))
            {
                if (!TryParseName(System.IO.Path.GetFileName(dir), out int pid, out long? start) || pid == Environment.ProcessId || OwnerIsAlive(pid, start))
                {
                    continue;
                }

                try
                {
                    Directory.Delete(dir, recursive: true);
                    removed++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Still mapped (Windows) or not ours to delete: leave it.
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            // The parent is not readable: nothing to clean.
        }

        return removed;
    }

    /// <summary>
    /// Reads <c>pfc-&lt;pid&gt;-&lt;start&gt;-&lt;guid&gt;</c>; also the earlier form without the start moment, which gives a null
    /// <paramref name="start"/>. Anything else is not a ring folder.
    /// </summary>
    private static bool TryParseName(string name, out int pid, out long? start)
    {
        pid = 0;
        start = null;
        string[] parts = name.Split('-');
        if (parts.Length is not (3 or 4) || parts[0] != "pfc"
            || !int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out pid)
            || parts[^1].Length != 32 || !parts[^1].All(Uri.IsHexDigit))
        {
            return false;
        }

        if (parts.Length == 4)
        {
            if (!long.TryParse(parts[2], System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out long token))
            {
                return false;
            }

            start = token;
        }

        return true;
    }

    /// <summary>True when the process that made the folder still runs (or cannot be inspected), so the folder must stay.</summary>
    private static bool OwnerIsAlive(int pid, long? start)
    {
        (bool Exists, bool Known, long Token) now = ProcessStart(pid);
        if (!now.Exists)
        {
            return false;
        }

        // Without a start moment on either side there is nothing to compare: a live process keeps the folder.
        return !now.Known || start is null or 0 || now.Token == start;
    }

    /// <summary>
    /// The moment a process started, as a number that every process on this machine reads the same: on Linux the start
    /// time in clock ticks since boot from <c>/proc</c> (exact, and not shifted when the wall clock is corrected),
    /// elsewhere the start time the operating system recorded.
    /// </summary>
    private static (bool Exists, bool Known, long Token) ProcessStart(int pid)
    {
        if (OperatingSystem.IsLinux())
        {
            try
            {
                // "pid (name) state ppid ... starttime ...": the name may contain spaces and brackets, so count from the last ')'.
                string stat = File.ReadAllText($"/proc/{pid.ToString(System.Globalization.CultureInfo.InvariantCulture)}/stat");
                string[] fields = stat[(stat.LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return fields.Length > 19 && long.TryParse(fields[19], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long ticks)
                    ? (true, true, ticks)
                    : (true, false, 0);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return (false, false, 0);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return (true, false, 0);
            }
        }

        try
        {
            using System.Diagnostics.Process p = System.Diagnostics.Process.GetProcessById(pid);
            return p.HasExited ? (false, false, 0) : (true, true, p.StartTime.ToUniversalTime().Ticks);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return (false, false, 0); // no such process (any more)
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return (true, false, 0); // one we may not inspect, for example of another user
        }
    }

    /// <summary>Ring file path for an output id.</summary>
    public string PathFor(string outputId)
    {
        foreach (char c in System.IO.Path.GetInvalidFileNameChars())
        {
            outputId = outputId.Replace(c, '_');
        }

        return System.IO.Path.Combine(Path, outputId + ".ring");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A reader still maps a ring (Windows). The folder is under the temp folder; the OS cleans it up.
        }
    }
}
