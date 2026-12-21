// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Pfc.Storage;

namespace Pfc.App;

/// <summary>Keys of the application's entries in the library settings (the desktop UI writes the same keys).</summary>
public static class AppSettings
{
    /// <summary>UI language: "en" or "nl".</summary>
    public const string Language = "ui.language";

    /// <summary>Id of the service that was open last.</summary>
    public const string LastServiceId = "ui.last_service_id";

    /// <summary>Audience screen enabled ("1"/"0").</summary>
    public const string AudienceEnabled = "outputs.audience_enabled";

    /// <summary>Monitor index of the audience screen (engine numbering, 0 = first).</summary>
    public const string AudienceMonitor = "outputs.audience_monitor";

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
        int? monitor = int.TryParse(Get(AudienceMonitor, string.Empty), NumberStyles.None, CultureInfo.InvariantCulture, out int m) ? m : null;
        return new AppOutputSettings(
            Get(AudienceEnabled, "1") != "0",
            monitor,
            Get(NdiAudience, "PfC Audience"),
            Get(NdiStream, "PfC Stream"),
            Get(NdiStage, "PfC Stage"),
            Get(Transition, "cut") == "fade" ? "fade" : "cut",
            int.TryParse(Get(TransitionMs, "400"), NumberStyles.None, CultureInfo.InvariantCulture, out int ms) ? Math.Clamp(ms, 50, 5000) : 400,
            Get(LogoPath, string.Empty) is { Length: > 0 } logo ? logo : null);
    }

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
/// <param name="AudienceScreenEnabled">Whether the audience screen window is open.</param>
/// <param name="AudienceMonitorIndex">Monitor of the audience screen in the engine's numbering (0 = first), or null for the first.</param>
/// <param name="AudienceNdiName">NDI source name of the audience output.</param>
/// <param name="StreamNdiName">NDI source name of the stream output (with alpha).</param>
/// <param name="StageNdiName">NDI source name of the stage output.</param>
/// <param name="DefaultTransition">"cut" or "fade".</param>
/// <param name="TransitionMilliseconds">Duration of a fade.</param>
/// <param name="LogoImagePath">The image shown by Logo, or null.</param>
public sealed record AppOutputSettings(
    bool AudienceScreenEnabled = true,
    int? AudienceMonitorIndex = null,
    string AudienceNdiName = "PfC Audience",
    string StreamNdiName = "PfC Stream",
    string StageNdiName = "PfC Stage",
    string DefaultTransition = "cut",
    int TransitionMilliseconds = 400,
    string? LogoImagePath = null);
