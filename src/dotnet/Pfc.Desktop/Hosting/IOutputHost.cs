// SPDX-License-Identifier: GPL-3.0-only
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

/// <summary>A monitor the audience screen can be placed on.</summary>
public sealed record MonitorInfo(string Id, string Name, int Width, int Height, bool IsPrimary);

/// <summary>The NDI summary of the status bar.</summary>
/// <param name="RuntimeAvailable">False when the NDI runtime is not installed.</param>
/// <param name="SourceCount">Number of NDI sources this machine sends.</param>
/// <param name="ReceiverCount">Number of receivers connected to them.</param>
/// <param name="Message">Guidance or error text, or null.</param>
public sealed record NdiSummary(bool RuntimeAvailable, int SourceCount, int ReceiverCount, string? Message = null);

/// <summary>The output settings the operator can change. Persisted by the desktop app in the library settings; applied by the host.</summary>
/// <param name="AudienceScreenEnabled">Whether the audience screen window is open.</param>
/// <param name="AudienceMonitorId">The monitor of the audience screen, or null for the default.</param>
/// <param name="AudienceNdiName">NDI source name of the audience output.</param>
/// <param name="StreamNdiName">NDI source name of the stream output (with alpha).</param>
/// <param name="StageNdiName">NDI source name of the stage output.</param>
/// <param name="DefaultTransition">"cut" or "fade".</param>
/// <param name="TransitionMilliseconds">Duration of a fade.</param>
/// <param name="LogoImagePath">The image shown by Logo (F2), or null.</param>
public sealed record OutputSettings(
    bool AudienceScreenEnabled = true,
    string? AudienceMonitorId = null,
    string AudienceNdiName = "PfC Audience",
    string StreamNdiName = "PfC Stream",
    string StageNdiName = "PfC Stage",
    string DefaultTransition = "cut",
    int TransitionMilliseconds = 400,
    string? LogoImagePath = null);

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
    /// <summary>The monitors that are connected right now.</summary>
    IReadOnlyList<MonitorInfo> GetMonitors();

    /// <summary>Applies new output settings (also called once at start-up with the stored settings).</summary>
    Task ApplyAsync(OutputSettings settings, CancellationToken cancellationToken = default);
}
