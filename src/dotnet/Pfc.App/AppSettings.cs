// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Pfc.Domain;
using Pfc.Engine.Client;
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

    /// <summary>The keys of the audience output. Its screen keys are those of version 0.1, when only this output could have a screen.</summary>
    public static OutputRouteKeys Audience { get; } = new("audience");

    /// <summary>The keys of the stream output.</summary>
    public static OutputRouteKeys Stream { get; } = new("stream");

    /// <summary>The keys of the stage output.</summary>
    public static OutputRouteKeys Stage { get; } = new("stage");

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
        AppOutputRoute Route(OutputRouteKeys keys, AppOutputRoute fallback)
        {
            string layout = Get(keys.MonitorLayout, string.Empty);
            (int? monitor, MonitorRect? rect) = ParseMonitor(Get(keys.Monitor, string.Empty), Get(keys.MonitorRect, string.Empty), layout);
            return new AppOutputRoute(
                Get(keys.NdiName, fallback.NdiName),
                Get(keys.NdiEnabled, "1") != "0", // the three NDI sources were always on before they had a switch
                Get(keys.ScreenEnabled, "0") == "1", // off until the operator chose a monitor and switched it on
                monitor,
                rect,
                rect is null ? null : Get(keys.MonitorName, string.Empty) is { Length: > 0 } name ? name : null,
                rect is null || layout.Length == 0 ? null : layout);
        }

        var defaults = new AppOutputSettings();
        return new AppOutputSettings
        {
            Audience = Route(Audience, defaults.Audience),
            Stream = Route(Stream, defaults.Stream),
            Stage = Route(Stage, defaults.Stage),
            DefaultTransition = Get(Transition, "cut") == "fade" ? "fade" : "cut",
            TransitionMilliseconds = int.TryParse(Get(TransitionMs, "400"), NumberStyles.None, CultureInfo.InvariantCulture, out int ms) ? Math.Clamp(ms, 50, 5000) : 400,
            LogoImagePath = Get(LogoPath, string.Empty) is { Length: > 0 } logo ? logo : null,
        };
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
    public static (int? Index, MonitorRect? Rect) ParseMonitor(string? indexText, string? rectText, string? layoutText = null)
    {
        int? index = int.TryParse(indexText, NumberStyles.None, CultureInfo.InvariantCulture, out int m) ? m : null;
        MonitorRect? rect = ParseRect(rectText);
        bool unreadable = (!string.IsNullOrWhiteSpace(rectText) && rect is null) || !MonitorLayout.TryParse(layoutText, out _);
        return unreadable ? (null, null) : (index, rect);
    }

    /// <summary>Parses "x,y,width,height"; null when it is not that.</summary>
    public static MonitorRect? ParseRect(string? text)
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
            ? new MonitorRect(x, y, w, h)
            : null;
    }

    /// <summary>The text form of a rectangle, "x,y,width,height".</summary>
    public static string FormatRect(MonitorRect r) =>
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

/// <summary>The settings keys of one output (<c>audience</c>, <c>stream</c> or <c>stage</c>).</summary>
public sealed class OutputRouteKeys
{
    internal OutputRouteKeys(string output)
    {
        ScreenEnabled = $"outputs.{output}_enabled";
        Monitor = $"outputs.{output}_monitor";
        MonitorRect = $"outputs.{output}_monitor_rect";
        MonitorName = $"outputs.{output}_monitor_name";
        MonitorLayout = $"outputs.{output}_monitor_layout";
        NdiName = $"outputs.ndi_{output}";
        NdiEnabled = $"outputs.ndi_{output}_enabled";
    }

    /// <summary>Whether the output has a window on a screen ("1"/"0").</summary>
    public string ScreenEnabled { get; }

    /// <summary>Monitor index (engine numbering, 0 = first).</summary>
    public string Monitor { get; }

    /// <summary>Position and size of the monitor as "x,y,width,height" in physical pixels (matched first by the engine).</summary>
    public string MonitorRect { get; }

    /// <summary>The system's name of the monitor, as the engine reported it when the operator chose it.</summary>
    public string MonitorName { get; }

    /// <summary>The rectangles of all monitors that were connected when the operator chose (<see cref="Pfc.Engine.Client.MonitorLayout"/>).</summary>
    public string MonitorLayout { get; }

    /// <summary>NDI source name.</summary>
    public string NdiName { get; }

    /// <summary>Whether the output is sent over NDI ("1"/"0"; absent = on).</summary>
    public string NdiEnabled { get; }
}

/// <summary>Where one output goes: a window on a local screen (for example over HDMI), an NDI source, both or neither.</summary>
/// <param name="NdiName">NDI source name.</param>
/// <param name="NdiEnabled">Whether the output is sent over NDI.</param>
/// <param name="ScreenEnabled">Whether the window is open. Off by default: it opens only after the operator chose a monitor.</param>
/// <param name="MonitorIndex">Monitor in the engine's numbering (0 = first), or null when none was chosen (then no window opens).</param>
/// <param name="MonitorRect">Position and size of the chosen monitor. When given, it identifies the monitor: the engine never falls back to the index.</param>
/// <param name="MonitorName">The system's name of the chosen monitor; with a rectangle given, the monitor must have this name too (null: the rectangle alone).</param>
/// <param name="MonitorLayout">The set of monitors at the moment of choosing; with a rectangle given, the monitor only counts while it is unchanged (null: no such condition).</param>
public sealed record AppOutputRoute(
    string NdiName,
    bool NdiEnabled = true,
    bool ScreenEnabled = false,
    int? MonitorIndex = null,
    MonitorRect? MonitorRect = null,
    string? MonitorName = null,
    string? MonitorLayout = null);

/// <summary>The output settings the application applies.</summary>
public sealed record AppOutputSettings
{
    /// <summary>What the audience sees.</summary>
    public AppOutputRoute Audience { get; init; } = new("PfC Audience");

    /// <summary>The text for the stream: transparent over NDI, on black on a screen.</summary>
    public AppOutputRoute Stream { get; init; } = new("PfC Stream");

    /// <summary>What the people on the stage see.</summary>
    public AppOutputRoute Stage { get; init; } = new("PfC Stage");

    /// <summary>"cut" or "fade".</summary>
    public string DefaultTransition { get; init; } = "cut";

    /// <summary>Duration of a fade.</summary>
    public int TransitionMilliseconds { get; init; } = 400;

    /// <summary>The image shown by Logo, or null.</summary>
    public string? LogoImagePath { get; init; }

    /// <summary>These settings with the window of one output switched on or off.</summary>
    public AppOutputSettings WithScreen(OutputProfile output, bool on) => With(output, r => r with { ScreenEnabled = on });

    /// <summary>These settings with the NDI source of one output switched on or off.</summary>
    public AppOutputSettings WithNdi(OutputProfile output, bool on) => With(output, r => r with { NdiEnabled = on });

    private AppOutputSettings With(OutputProfile output, Func<AppOutputRoute, AppOutputRoute> change) => output switch
    {
        OutputProfile.Stream => this with { Stream = change(Stream) },
        OutputProfile.Stage => this with { Stage = change(Stage) },
        _ => this with { Audience = change(Audience) },
    };
}
