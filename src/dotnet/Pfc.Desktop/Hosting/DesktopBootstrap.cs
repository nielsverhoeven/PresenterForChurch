// SPDX-License-Identifier: GPL-3.0-only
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
    public static string DefaultServiceName(string language) => language == "nl" ? "Zondagse dienst" : "Sunday service";

    /// <summary>Parses <c>--library &lt;path&gt;</c> and <c>--no-engine</c>; falls back to <c>PFC_LIBRARY</c>.</summary>
    public static DesktopOptions ParseArguments(IReadOnlyList<string> args, Func<string, string?>? getEnvironmentVariable = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        string? library = null;
        bool noEngine = false;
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
        }

        library ??= (getEnvironmentVariable ?? Environment.GetEnvironmentVariable)(LibraryEnvironmentVariable);
        return new DesktopOptions(string.IsNullOrWhiteSpace(library) ? null : library, noEngine);
    }

    /// <summary>The library path: explicit option, or <c>PresenterForChurch/library.db</c> in the per-user application data folder.</summary>
    public static string ResolveLibraryPath(DesktopOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!string.IsNullOrWhiteSpace(options.LibraryPath))
        {
            return Path.GetFullPath(options.LibraryPath);
        }

        string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create);
        if (string.IsNullOrEmpty(root))
        {
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        }

        return Path.Combine(root, "PresenterForChurch", "library.db");
    }

    /// <summary>Opens the library, and on first run seeds one empty service.</summary>
    public static async Task<LibraryDatabase> OpenLibraryAsync(DesktopOptions options, CancellationToken cancellationToken = default)
    {
        LibraryDatabase db = await LibraryDatabase.OpenAsync(ResolveLibraryPath(options), null, cancellationToken).ConfigureAwait(false);
        try
        {
            await SeedFirstRunAsync(db, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            db.Dispose();
            throw;
        }

        return db;
    }

    /// <summary>Creates the "Sunday service" when the library has no service at all.</summary>
    public static async Task SeedFirstRunAsync(LibraryDatabase db, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        if ((await db.Services.ListAsync(cancellationToken).ConfigureAwait(false)).Count > 0)
        {
            return;
        }

        string language = await db.Settings.GetAsync(SettingNames.Language, cancellationToken).ConfigureAwait(false) ?? "en";
        await db.Services.SaveAsync(new Service { Name = DefaultServiceName(language) }, cancellationToken).ConfigureAwait(false);
    }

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
    private readonly LibraryDatabase _db;

    /// <summary>Creates the sink.</summary>
    public LibraryUsageSink(LibraryDatabase db) => _db = db;

    /// <inheritdoc />
    public void SongWentLive(SongUsage usage)
    {
        try
        {
            _db.Usage.LogAsync(usage).GetAwaiter().GetResult();
        }
        catch (StorageException)
        {
            // Usage logging must never disturb the service.
        }
    }
}

/// <summary>Keys of the desktop app's own entries in the library settings.</summary>
public static class SettingNames
{
    /// <summary>UI language: "en" or "nl".</summary>
    public const string Language = "ui.language";

    /// <summary>"1" when preview mode is on.</summary>
    public const string PreviewMode = "ui.preview_mode";

    /// <summary>"1" to stop at the end of an item.</summary>
    public const string StopAtEnd = "ui.stop_at_end";

    /// <summary>Slide grid size: S, M or L.</summary>
    public const string GridSize = "ui.grid_size";

    /// <summary>Id of the service that was open last.</summary>
    public const string LastServiceId = "ui.last_service_id";

    /// <summary>Audience screen enabled ("1"/"0").</summary>
    public const string AudienceEnabled = "outputs.audience_enabled";

    /// <summary>Monitor id of the audience screen.</summary>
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
}
