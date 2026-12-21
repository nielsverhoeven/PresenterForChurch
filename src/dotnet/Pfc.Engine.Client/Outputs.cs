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

/// <summary>A screen window.</summary>
/// <param name="MonitorIndex">Index into the monitor list of the OS (0 = first).</param>
/// <param name="Fullscreen">Borderless fullscreen on that monitor.</param>
/// <param name="Windowed">A normal resizable window (debugging); wins over <paramref name="Fullscreen"/>.</param>
public sealed record ScreenTarget(int MonitorIndex = 0, bool Fullscreen = true, bool Windowed = false) : OutputTarget;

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

/// <summary>Options of <see cref="OutputPlan.CreateDefault"/>.</summary>
public sealed record OutputPlanOptions
{
    /// <summary>Add a fullscreen Audience window.</summary>
    public bool AudienceScreen { get; init; }

    /// <summary>Monitor for the audience window.</summary>
    public int AudienceMonitorIndex { get; init; }

    /// <summary>Open the audience window as a normal window instead of fullscreen (debugging).</summary>
    public bool AudienceScreenWindowed { get; init; }

    /// <summary>Add the three NDI sources.</summary>
    public bool Ndi { get; init; } = true;

    /// <summary>Add the three small preview rings.</summary>
    public bool Previews { get; init; } = true;

    /// <summary>NDI name of the audience source.</summary>
    public string AudienceSourceName { get; init; } = "PFC Audience";

    /// <summary>NDI name of the stream (alpha) source.</summary>
    public string StreamSourceName { get; init; } = "PFC Stream";

    /// <summary>NDI name of the stage source.</summary>
    public string StageSourceName { get; init; } = "PFC Stage";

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
    /// The v0.1 default (design 03): optional Audience screen; NDI "PFC Audience" 1080p30 UYVY, "PFC Stream" 1080p60
    /// UYVA, "PFC Stage" 1080p30 UYVY; three preview rings. Ring files are created in <paramref name="rings"/>.
    /// </summary>
    public static OutputPlan CreateDefault(RingDirectory rings, OutputPlanOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(rings);
        options ??= new OutputPlanOptions();
        var list = new List<OutputDefinition>();
        if (options.AudienceScreen)
        {
            list.Add(new OutputDefinition(Ids.AudienceScreen, "Audience screen", OutputProfile.Audience, 1920, 1080, FrameRate.Fps60,
                new ScreenTarget(options.AudienceMonitorIndex, Fullscreen: !options.AudienceScreenWindowed, Windowed: options.AudienceScreenWindowed)));
        }

        if (options.Ndi)
        {
            list.Add(new OutputDefinition(Ids.NdiAudience, options.AudienceSourceName, OutputProfile.Audience, 1920, 1080, FrameRate.Fps30,
                new NdiTarget(options.AudienceSourceName, false, rings.PathFor(Ids.NdiAudience))));
            list.Add(new OutputDefinition(Ids.NdiStream, options.StreamSourceName, OutputProfile.Stream, 1920, 1080, FrameRate.Fps60,
                new NdiTarget(options.StreamSourceName, true, rings.PathFor(Ids.NdiStream))));
            list.Add(new OutputDefinition(Ids.NdiStage, options.StageSourceName, OutputProfile.Stage, 1920, 1080, FrameRate.Fps30,
                new NdiTarget(options.StageSourceName, false, rings.PathFor(Ids.NdiStage))));
        }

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
        string path = System.IO.Path.Combine(parent, $"pfc-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return new RingDirectory(path);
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
