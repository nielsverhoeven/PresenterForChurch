// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Show;
using Pfc.Storage;

namespace Pfc.App;

/// <summary>Opening the library: path resolution, first-run seeding. Shared by the desktop app and the headless host.</summary>
public static class LibraryBootstrap
{
    /// <summary>Name of the seeded first service per language.</summary>
    public static string DefaultServiceName(string language) => language == "nl" ? "Zondagse dienst" : "Sunday service";

    /// <summary>The library path: the explicit one, or <c>PresenterForChurch/library.db</c> in the per-user application data folder.</summary>
    public static string ResolveLibraryPath(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return Path.GetFullPath(explicitPath);
        }

        string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create);
        if (string.IsNullOrEmpty(root))
        {
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        }

        return Path.Combine(root, "PresenterForChurch", "library.db");
    }

    /// <summary>Opens the library, and on first run seeds one empty service.</summary>
    public static async Task<LibraryDatabase> OpenAsync(string? explicitPath, CancellationToken cancellationToken = default)
    {
        LibraryDatabase db = await LibraryDatabase.OpenAsync(ResolveLibraryPath(explicitPath), null, cancellationToken).ConfigureAwait(false);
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

        string language = await db.Settings.GetAsync(AppSettings.Language, cancellationToken).ConfigureAwait(false) ?? "en";
        await db.Services.SaveAsync(new Service { Name = DefaultServiceName(language) }, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Writes CCLI usage records of songs that go live to the library (called by <see cref="ShowController"/> on a background thread).</summary>
public sealed class LibraryUsageSink : IShowUsageSink
{
    private readonly LibraryDatabase _db;

    /// <summary>Creates the sink.</summary>
    public LibraryUsageSink(LibraryDatabase db) => _db = db ?? throw new ArgumentNullException(nameof(db));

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
