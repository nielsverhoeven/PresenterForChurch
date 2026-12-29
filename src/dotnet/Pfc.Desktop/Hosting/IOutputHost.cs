// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Engine.Client;

namespace Pfc.Desktop.Hosting;

/// <summary>Kind of output.</summary>
public enum OutputKind
{
    /// <summary>A screen (projector or monitor).</summary>
    Display,

    /// <summary>An NDI source on the network.</summary>
    Ndi,
}

/// <summary>Health of an output; drives the colour of the status dot.</summary>
public enum OutputState
{
    /// <summary>Switched off or not configured (grey).</summary>
    Off,

    /// <summary>Running (green).</summary>
    Ok,

    /// <summary>Starting or degraded (orange).</summary>
    Warning,

    /// <summary>Failed (red).</summary>
    Error,
}

/// <summary>One output as the operator sees it.</summary>
/// <param name="Id">Stable id.</param>
/// <param name="Name">Display name (for NDI the source name).</param>
/// <param name="Kind">Display or NDI.</param>
/// <param name="Profile">The output profile: <c>Audience</c>, <c>Stream</c> or <c>Stage</c>.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="FrameRate">Frames per second.</param>
/// <param name="State">Health.</param>
/// <param name="Message">Short text for orange or red states, otherwise null.</param>
public sealed record OutputInfo(string Id, string Name, OutputKind Kind, string Profile, int Width, int Height, double FrameRate, OutputState State, string? Message = null);

/// <summary>
/// A monitor an output can be placed on. <see cref="Id"/> is the monitor's index in the engine's list;
/// <see cref="X"/>/<see cref="Y"/>/<see cref="Width"/>/<see cref="Height"/> are its rectangle in physical pixels, which
/// is what identifies the monitor together with <see cref="SystemName"/> (indices shift when a monitor is plugged in or
/// out). <see cref="Name"/> is the label for the operator; <see cref="SystemName"/> is the name the engine reported
/// (empty when the list does not come from the engine).
/// </summary>
public sealed record MonitorInfo(string Id, string Name, int Width, int Height, bool IsPrimary, int X = 0, int Y = 0, string SystemName = "")
{
    /// <summary>The set of these monitors as stored in the settings (<c>Pfc.Engine.Client.MonitorLayout</c>).</summary>
    public static string LayoutOf(IEnumerable<MonitorInfo> monitors) =>
        MonitorLayout.Format(monitors.Select(m => new MonitorRect(m.X, m.Y, m.Width, m.Height)));

    /// <summary>The rectangle as stored in the settings: <c>x,y,width,height</c>.</summary>
    public string Rect => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{X},{Y},{Width},{Height}");

    /// <summary>
    /// The monitor the operator chose, when it is connected; never a guess. The one rule, the same in the engine
    /// (<c>pick_monitor</c>): <b>a stored rectangle is the choice, and a stored name must agree with it</b>. With a
    /// rectangle stored, only the monitor at exactly that place, of that size and with that name is the chosen one; when it
    /// is gone there is none, whatever the stored number says (the list is renumbered when a monitor is unplugged, and the
    /// number then usually names the operator's own screen). The name tells apart two monitors that have the same rectangle
    /// at different moments: when a projector that was the primary display is unplugged, the operator's screen takes its
    /// place at the origin. A choice stored without a name (older settings) goes by the rectangle alone; the number only
    /// counts for a choice stored without a rectangle.
    /// </summary>
    /// <param name="monitors">The monitors that are connected now.</param>
    /// <param name="storedRect">The stored rectangle (<c>x,y,width,height</c>), or empty.</param>
    /// <param name="storedId">The stored monitor number, or empty.</param>
    /// <param name="storedName">The stored system name, or empty.</param>
    /// <param name="storedLayout">The stored set of monitors (<see cref="LayoutOf"/>), or empty. When stored, the choice only
    /// counts while all of those monitors are still connected at their place: the operator's screen can take over the place and
    /// even the name of an unplugged monitor, but then one of them is missing. A monitor that was added does not matter.</param>
    public static MonitorInfo? Chosen(IEnumerable<MonitorInfo> monitors, string? storedRect, string? storedId, string? storedName = null, string? storedLayout = null)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        if (!string.IsNullOrWhiteSpace(storedRect))
        {
            monitors = [.. monitors];
            if (!string.IsNullOrWhiteSpace(storedLayout)
                && !(MonitorLayout.TryParse(storedLayout, out IReadOnlyList<MonitorRect> then)
                    && MonitorLayout.StillThere(monitors.Select(m => new MonitorRect(m.X, m.Y, m.Width, m.Height)), then)))
            {
                return null;
            }

            return monitors.FirstOrDefault(m => m.Rect == storedRect && (string.IsNullOrEmpty(storedName) || m.SystemName == storedName));
        }

        return string.IsNullOrWhiteSpace(storedId) ? null : monitors.FirstOrDefault(m => m.Id == storedId);
    }
}

/// <summary>The NDI summary of the status bar.</summary>
/// <param name="RuntimeAvailable">False when the NDI runtime is not installed.</param>
/// <param name="SourceCount">Number of NDI sources this machine sends.</param>
/// <param name="ReceiverCount">Number of receivers connected to them.</param>
/// <param name="Message">Guidance or error text, or null.</param>
public sealed record NdiSummary(bool RuntimeAvailable, int SourceCount, int ReceiverCount, string? Message = null);

/// <summary>Where one output goes: a window on a local screen (for example over HDMI), an NDI source, both or neither.</summary>
/// <param name="NdiName">NDI source name.</param>
/// <param name="NdiEnabled">Whether the output is sent over NDI.</param>
/// <param name="ScreenEnabled">Whether the window is open.</param>
/// <param name="MonitorId">The number of the chosen monitor, or null when none was chosen.</param>
/// <param name="MonitorRect">The chosen monitor's rectangle (<c>x,y,width,height</c>), or null.</param>
/// <param name="MonitorName">The chosen monitor's system name, or null.</param>
/// <param name="MonitorLayout">The set of monitors at the moment of choosing, or null.</param>
public sealed record OutputRouteSettings(
    string NdiName,
    bool NdiEnabled = true,
    bool ScreenEnabled = false,
    string? MonitorId = null,
    string? MonitorRect = null,
    string? MonitorName = null,
    string? MonitorLayout = null);

/// <summary>The output settings the operator can change. Persisted by the desktop app in the library settings; applied by the host.</summary>
public sealed record OutputSettings
{
    /// <summary>What the audience sees.</summary>
    public OutputRouteSettings Audience { get; init; } = new("PfC Audience");

    /// <summary>The text for the stream: transparent over NDI, on black on a screen.</summary>
    public OutputRouteSettings Stream { get; init; } = new("PfC Stream");

    /// <summary>What the people on the stage see.</summary>
    public OutputRouteSettings Stage { get; init; } = new("PfC Stage");

    /// <summary>"cut" or "fade".</summary>
    public string DefaultTransition { get; init; } = "cut";

    /// <summary>Duration of a fade.</summary>
    public int TransitionMilliseconds { get; init; } = 400;

    /// <summary>The image shown by Logo (F2), or null.</summary>
    public string? LogoImagePath { get; init; }

    /// <summary>The settings of one output.</summary>
    public OutputRouteSettings Of(OutputProfile output) => output switch
    {
        OutputProfile.Stream => Stream,
        OutputProfile.Stage => Stage,
        _ => Audience,
    };

    /// <summary>These settings with those of one output replaced.</summary>
    public OutputSettings With(OutputProfile output, OutputRouteSettings route) => output switch
    {
        OutputProfile.Stream => this with { Stream = route },
        OutputProfile.Stage => this with { Stage = route },
        _ => this with { Audience = route },
    };
}

/// <summary>Read-only view of the state of the outputs (status bar and Outputs screen).</summary>
public interface IOutputStatusSource
{
    /// <summary>All outputs. Replaced as a whole when something changes; never null.</summary>
    IReadOnlyList<OutputInfo> Outputs { get; }

    /// <summary>The NDI summary.</summary>
    NdiSummary Ndi { get; }

    /// <summary>Raised (from any thread) when <see cref="Outputs"/> or <see cref="Ndi"/> changed. Handlers must be quick.</summary>
    event Action? Changed;
}

/// <summary>The outputs, with the operations of the Outputs screen.</summary>
public interface IOutputHost : IOutputStatusSource
{
    /// <summary>The monitors that are connected right now (the engine's own list when it is running).</summary>
    IReadOnlyList<MonitorInfo> GetMonitors();

    /// <summary>Starts a new engine at once, also when the engine failed and is waiting for its slow retry.</summary>
    void RestartEngine();

    /// <summary>Raised (any thread) after the operator closed the window of an output on the engine side (Esc or Alt+F4): it is switched off.</summary>
    event Action<OutputProfile>? ScreenClosed;

    /// <summary>Applies new output settings (also called once at start-up with the stored settings).</summary>
    Task ApplyAsync(OutputSettings settings, CancellationToken cancellationToken = default);

    /// <summary>
    /// Switches one way out of one output on or off and changes nothing else: what happened to the other outputs since the
    /// click (a window the operator closed) stands.
    /// </summary>
    Task SwitchAsync(OutputProfile output, OutputKind kind, bool enabled, CancellationToken cancellationToken = default);
}
