// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Pfc.Domain;
using Pfc.Storage;
using Pfc.Sync;

namespace Pfc.App;

/// <summary>Keys of the application's entries in the library settings (the desktop UI writes the same keys).</summary>
public static class AppSettings
{
    /// <summary>
    /// The language chosen on this computer: a code of <see cref="UiLanguages"/>. Absent or empty: the preferred language of the
    /// church (<see cref="LanguageIn"/>).
    /// </summary>
    public const string Language = "ui.language";

    /// <summary>The language of the interface: the own choice, else the preferred language of the church, else English.</summary>
    public static string LanguageIn(IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.GetValueOrDefault(Language) is { Length: > 0 } own
            ? UiLanguages.Normalize(own)
            : UiLanguages.Normalize(settings.GetValueOrDefault(SyncSettingKeys.Language));
    }

    /// <summary>Id of the service that was open last.</summary>
    public const string LastServiceId = "ui.last_service_id";

    /// <summary>Audience screen enabled ("1"/"0").</summary>
    public const string AudienceEnabled = "outputs.audience_enabled";

    /// <summary>Monitor index of the audience screen (engine numbering, 0 = first).</summary>
    public const string AudienceMonitor = "outputs.audience_monitor";

    /// <summary>Position and size of the audience monitor as "x,y,width,height" in physical pixels (matched first by the engine).</summary>
    public const string AudienceMonitorRect = "outputs.audience_monitor_rect";

    /// <summary>The system's name of the audience monitor, as the engine reported it when the operator chose it.</summary>
    public const string AudienceMonitorName = "outputs.audience_monitor_name";

    /// <summary>The rectangles of all monitors that were connected when the operator chose (<see cref="Pfc.Engine.Client.MonitorLayout"/>).</summary>
    public const string AudienceMonitorLayout = "outputs.audience_monitor_layout";

    /// <summary>NDI name of the audience output.</summary>
    public const string NdiAudience = "outputs.ndi_audience";

    /// <summary>NDI name of the stream output.</summary>
    public const string NdiStream = "outputs.ndi_stream";

    /// <summary>NDI name of the stage output.</summary>
    public const string NdiStage = "outputs.ndi_stage";

    /// <summary>Default transition: cut or fade.</summary>
    public const string Transition = "outputs.transition";

    /// <summary>Fade duration in milliseconds.</summary>
    public const string TransitionMs = "outputs.transition_ms";

    /// <summary>Path of the logo image.</summary>
    public const string LogoPath = "outputs.logo_path";

    /// <summary>IPv4 address the remote server listens on; empty = the first operational LAN interface.</summary>
    public const string RemoteBindAddress = "remote.bind_address";

    /// <summary>TCP port of the remote server.</summary>
    public const string RemotePort = "remote.port";

    /// <summary>Loads the output settings from the library (defaults for missing keys).</summary>
    public static async Task<AppOutputSettings> LoadOutputSettingsAsync(LibraryDatabase db, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        IReadOnlyDictionary<string, string> all = await db.Settings.GetAllAsync(cancellationToken).ConfigureAwait(false);
        string Get(string key, string fallback) => all.TryGetValue(key, out string? v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;
        string layout = Get(AudienceMonitorLayout, string.Empty);
        (int? monitor, Pfc.Engine.Client.MonitorRect? rect) = ParseMonitor(Get(AudienceMonitor, string.Empty), Get(AudienceMonitorRect, string.Empty), layout);
        return new AppOutputSettings(
            Get(AudienceEnabled, "0") == "1", // off until the operator chose a monitor and switched it on
            monitor,
            Get(NdiAudience, "PfC Audience"),
            Get(NdiStream, "PfC Stream"),
            Get(NdiStage, "PfC Stage"),
            Get(Transition, "cut") == "fade" ? "fade" : "cut",
            int.TryParse(Get(TransitionMs, "400"), NumberStyles.None, CultureInfo.InvariantCulture, out int ms) ? Math.Clamp(ms, 50, 5000) : 400,
            Get(LogoPath, string.Empty) is { Length: > 0 } logo ? logo : null,
            rect,
            rect is null ? null : Get(AudienceMonitorName, string.Empty) is { Length: > 0 } name ? name : null,
            rect is null || layout.Length == 0 ? null : layout);
    }

    /// <summary>
    /// Reads the stored monitor choice. A stored rectangle is the choice (the engine opens the window only on the monitor
    /// at exactly that place and of that size); a rectangle that is stored but cannot be read means "no monitor chosen",
    /// never "use the number": the number of a monitor shifts when one is unplugged.
    /// </summary>
    /// <param name="indexText">The stored monitor number, or empty.</param>
    /// <param name="rectText">The stored rectangle, or empty.</param>
    /// <param name="layoutText">The stored set of monitors, or empty. One that cannot be read means "no monitor chosen" as well.</param>
    /// <returns>The number (null = none chosen, no window opens) and the rectangle.</returns>
    public static (int? Index, Pfc.Engine.Client.MonitorRect? Rect) ParseMonitor(string? indexText, string? rectText, string? layoutText = null)
    {
        int? index = int.TryParse(indexText, NumberStyles.None, CultureInfo.InvariantCulture, out int m) ? m : null;
        Pfc.Engine.Client.MonitorRect? rect = ParseRect(rectText);
        bool unreadable = (!string.IsNullOrWhiteSpace(rectText) && rect is null) || !Pfc.Engine.Client.MonitorLayout.TryParse(layoutText, out _);
        return unreadable ? (null, null) : (index, rect);
    }

    /// <summary>Parses "x,y,width,height"; null when it is not that.</summary>
    public static Pfc.Engine.Client.MonitorRect? ParseRect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string[] p = text.Split(',');
        return p.Length == 4
            && int.TryParse(p[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int x)
            && int.TryParse(p[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int y)
            && int.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out int w)
            && int.TryParse(p[3], NumberStyles.None, CultureInfo.InvariantCulture, out int h)
            && w > 0 && h > 0
            ? new Pfc.Engine.Client.MonitorRect(x, y, w, h)
            : null;
    }

    /// <summary>The text form of a rectangle, "x,y,width,height".</summary>
    public static string FormatRect(Pfc.Engine.Client.MonitorRect r) =>
        string.Create(CultureInfo.InvariantCulture, $"{r.X},{r.Y},{r.Width},{r.Height}");

    /// <summary>Loads the remote-server settings (bind address text, port).</summary>
    public static async Task<(string? BindAddress, int Port)> LoadRemoteSettingsAsync(LibraryDatabase db, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        string? bind = await db.Settings.GetAsync(RemoteBindAddress, cancellationToken).ConfigureAwait(false);
        string? port = await db.Settings.GetAsync(RemotePort, cancellationToken).ConfigureAwait(false);
        return (string.IsNullOrWhiteSpace(bind) ? null : bind.Trim(),
            int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out int p) && p is > 0 and < 65536 ? p : Pfc.Server.RemoteServerOptions.DefaultPort);
    }
}

/// <summary>The output settings the application applies.</summary>
/// <param name="AudienceScreenEnabled">Whether the audience screen window is open. Off by default: the window opens only after the operator chose a monitor.</param>
/// <param name="AudienceMonitorIndex">Monitor of the audience screen in the engine's numbering (0 = first), or null when none was chosen (then no window opens).</param>
/// <param name="AudienceNdiName">NDI source name of the audience output.</param>
/// <param name="StreamNdiName">NDI source name of the stream output (with alpha).</param>
/// <param name="StageNdiName">NDI source name of the stage output.</param>
/// <param name="DefaultTransition">"cut" or "fade".</param>
/// <param name="TransitionMilliseconds">Duration of a fade.</param>
/// <param name="LogoImagePath">The image shown by Logo, or null.</param>
/// <param name="AudienceMonitorRect">Position and size of the chosen monitor. When given, it identifies the monitor: the engine never falls back to the index.</param>
/// <param name="AudienceMonitorLayout">The set of monitors at the moment of choosing; with a rectangle given, the monitor only counts while it is unchanged (null: no such condition).</param>
/// <param name="AudienceMonitorName">The system's name of the chosen monitor; with a rectangle given, the monitor must have this name too (null: the rectangle alone).</param>
public sealed record AppOutputSettings(
    bool AudienceScreenEnabled = false,
    int? AudienceMonitorIndex = null,
    string AudienceNdiName = "PfC Audience",
    string StreamNdiName = "PfC Stream",
    string StageNdiName = "PfC Stage",
    string DefaultTransition = "cut",
    int TransitionMilliseconds = 400,
    string? LogoImagePath = null,
    Pfc.Engine.Client.MonitorRect? AudienceMonitorRect = null,
    string? AudienceMonitorName = null,
    string? AudienceMonitorLayout = null);
