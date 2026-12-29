// SPDX-License-Identifier: GPL-3.0-only
using Pfc.App;
using Pfc.Domain;
using Pfc.Show;
using Pfc.Storage;

namespace Pfc.Desktop.Hosting;

/// <summary>Start-up helpers shared by the stand-alone host and the integrated one.</summary>
public static class DesktopBootstrap
{
    /// <summary>Environment variable that overrides the library path.</summary>
    public const string LibraryEnvironmentVariable = "PFC_LIBRARY";

    /// <summary>Name of the seeded first service per language.</summary>
    public static string DefaultServiceName(string language) => LibraryBootstrap.DefaultServiceName(language);

    /// <summary>Parses <c>--library &lt;path&gt;</c> and <c>--no-engine</c>; falls back to <c>PFC_LIBRARY</c>.</summary>
    public static DesktopOptions ParseArguments(IReadOnlyList<string> args, Func<string, string?>? getEnvironmentVariable = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        string? library = null;
        bool noEngine = false;
        bool windowed = false;
        bool demo = false;
        string? bind = null;
        int? port = null;
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] == "--library" && i + 1 < args.Count)
            {
                library = args[++i];
            }
            else if (args[i].StartsWith("--library=", StringComparison.Ordinal))
            {
                library = args[i]["--library=".Length..];
            }
            else if (args[i] == "--no-engine")
            {
                noEngine = true;
            }
            else if (args[i] == "--audience-windowed")
            {
                windowed = true;
            }
            else if (args[i] == "--demo")
            {
                demo = true;
            }
            else if (args[i] == "--bind" && i + 1 < args.Count)
            {
                bind = args[++i];
            }
            else if (args[i] == "--port" && i + 1 < args.Count && int.TryParse(args[i + 1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int p) && p is > 0 and < 65536)
            {
                port = p;
                i++;
            }
        }

        library ??= (getEnvironmentVariable ?? Environment.GetEnvironmentVariable)(LibraryEnvironmentVariable);
        return new DesktopOptions(string.IsNullOrWhiteSpace(library) ? null : library, noEngine, bind, port, windowed, demo);
    }

    /// <summary>The library path: explicit option, or <c>PresenterForChurch/library.db</c> in the per-user application data folder.</summary>
    public static string ResolveLibraryPath(DesktopOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return LibraryBootstrap.ResolveLibraryPath(options.LibraryPath);
    }

    /// <summary>Opens the library, and on first run seeds one empty service.</summary>
    public static Task<LibraryDatabase> OpenLibraryAsync(DesktopOptions options, CancellationToken cancellationToken = default) =>
        LibraryBootstrap.OpenAsync(options.LibraryPath, cancellationToken);

    /// <summary>Creates the "Sunday service" when the library has no service at all.</summary>
    public static Task SeedFirstRunAsync(LibraryDatabase db, CancellationToken cancellationToken = default) =>
        LibraryBootstrap.SeedFirstRunAsync(db, cancellationToken);

    /// <summary>The factory the app uses: the integrated host (engine, NDI, remote server), or the stand-alone one for <c>--no-engine</c>.</summary>
    public static Task<IAppHost> DefaultFactory(DesktopOptions options, CancellationToken cancellationToken) =>
        options.NoEngine ? StandaloneFactory(options, cancellationToken) : IntegratedAppHost.CreateAsync(options, cancellationToken);

    /// <summary>The stand-alone factory: real library and controller, no engine, no server.</summary>
    public static Task<IAppHost> StandaloneFactory(DesktopOptions options, CancellationToken cancellationToken) =>
        CreateStandaloneAsync(options, cancellationToken);

    private static async Task<IAppHost> CreateStandaloneAsync(DesktopOptions options, CancellationToken cancellationToken)
    {
        LibraryDatabase db = await OpenLibraryAsync(options, cancellationToken).ConfigureAwait(false);
        var show = new ShowController(new ShowOptions(), new LibraryUsageSink(db));
        return new NullAppHost(db, show);
    }
}

/// <summary>Writes CCLI usage records of songs that go live to the library (called by <see cref="ShowController"/> on a background thread).</summary>
public sealed class LibraryUsageSink : IShowUsageSink
{
    private readonly Pfc.App.LibraryUsageSink _inner;

    /// <summary>Creates the sink.</summary>
    public LibraryUsageSink(LibraryDatabase db) => _inner = new Pfc.App.LibraryUsageSink(db);

    /// <inheritdoc />
    public void SongWentLive(SongUsage usage) => _inner.SongWentLive(usage);
}

/// <summary>Keys of the desktop app's own entries in the library settings.</summary>
public static class SettingNames
{
    /// <summary>UI language: a code of <see cref="Pfc.Domain.UiLanguages"/>.</summary>
    public const string Language = "ui.language";

    /// <summary>"1" when preview mode is on.</summary>
    public const string PreviewMode = "ui.preview_mode";

    /// <summary>"1" to stop at the end of an item.</summary>
    public const string StopAtEnd = "ui.stop_at_end";

    /// <summary>Slide grid size of version 0.1: S, M or L. Only read, as the starting value of <see cref="TileWidth"/>.</summary>
    public const string GridSize = "ui.grid_size";

    /// <summary>Width of a slide tile in pixels.</summary>
    public const string TileWidth = "ui.tile_width";

    /// <summary>Slide view: grid, text or list.</summary>
    public const string SlideView = "ui.slide_view";

    /// <summary>"0" when the arrangement bar is hidden.</summary>
    public const string ArrangementBar = "ui.arrangement_bar";

    /// <summary>"0" when the source panel is hidden.</summary>
    public const string SourcePanel = "ui.source_panel";

    /// <summary>"0" when the Live column is hidden.</summary>
    public const string LiveColumn = "ui.live_column";

    /// <summary>Width of the source panel in pixels.</summary>
    public const string SourcePanelWidth = "ui.source_panel_width";

    /// <summary>Width of the Live column in pixels.</summary>
    public const string LiveColumnWidth = "ui.live_column_width";

    /// <summary>The operator's own section colours (<c>Kind=#RRGGBB;...</c>); absent = the design tokens.</summary>
    public const string SectionColors = "ui.section_colors";

    /// <summary>Id of the service that was open last.</summary>
    public const string LastServiceId = "ui.last_service_id";

    /// <summary>Audience screen enabled ("1"/"0").</summary>
    public const string AudienceEnabled = "outputs.audience_enabled";

    /// <summary>Monitor id of the audience screen.</summary>
    public const string AudienceMonitor = "outputs.audience_monitor";

    /// <summary>Rectangle (<c>x,y,width,height</c>, physical pixels) of the audience monitor.</summary>
    public const string AudienceMonitorRect = "outputs.audience_monitor_rect";

    /// <summary>The system's name of the audience monitor.</summary>
    public const string AudienceMonitorName = "outputs.audience_monitor_name";

    /// <summary>The rectangles of all monitors that were connected when the audience monitor was chosen.</summary>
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

    /// <summary>"1" when AI tools on this computer may connect.</summary>
    public const string AiEnabled = "ai.enabled";

    /// <summary>"1" when AI tools may change what is on the screens.</summary>
    public const string AiLiveControl = "ai.live_control";
}
