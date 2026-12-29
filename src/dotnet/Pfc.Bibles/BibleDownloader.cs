// SPDX-License-Identifier: GPL-3.0-only
using System.Data.Common;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Bibles;

/// <summary>Outcome of one translation in a batch.</summary>
/// <param name="Entry">The catalogue entry.</param>
/// <param name="Bible">The installed translation, or null when it failed.</param>
/// <param name="Error">Why it failed, or null.</param>
public sealed record BibleInstallResult(BibleCatalogEntry Entry, Bible? Bible, string? Error)
{
    /// <summary>True when the translation was installed.</summary>
    public bool Succeeded => Bible is not null;

    /// <summary>The failure behind <see cref="Error"/>, with its reason, or null.</summary>
    public BibleDownloadException? Failure { get; init; }
}

/// <summary>A catalogue entry with whether it is already in the library.</summary>
/// <param name="Entry">The catalogue entry.</param>
/// <param name="Installed">The translation in the library with the same id, or null.</param>
public sealed record BibleCatalogStatus(BibleCatalogEntry Entry, Bible? Installed)
{
    /// <summary>True when the library has a translation with this id.</summary>
    public bool IsInstalled => Installed is not null;
}

/// <summary>
/// Downloads translations of the <see cref="BibleCatalog"/> and stores them in the PfC library. A file is fetched over HTTPS to a
/// temporary file, must have exactly the size and SHA-256 the catalogue records, and is only then converted and written in one
/// transaction: a failed or cancelled install leaves the library as it was. Network and disk work run off the caller's thread;
/// never call this from the cue path.
/// </summary>
public sealed class BibleDownloader
{
    private readonly BibleRepository _bibles;
    private readonly HttpClient _http;

    /// <summary>Folder for the temporary download; the system temp folder by default.</summary>
    internal string TempDirectory { get; init; } = Path.GetTempPath();

    /// <summary>How long the download may stay without receiving any data before it is given up.</summary>
    internal TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Creates a downloader.</summary>
    /// <param name="bibles">The library's Bible store (<c>LibraryDatabase.Bibles</c>).</param>
    /// <param name="http">HTTP client, owned by the caller; <see cref="CreateHttpClient"/> makes a suitable one.</param>
    public BibleDownloader(BibleRepository bibles, HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(bibles);
        ArgumentNullException.ThrowIfNull(http);
        _bibles = bibles;
        _http = http;
    }

    /// <inheritdoc cref="BibleFileFetcher.CreateHttpClient"/>
    public static HttpClient CreateHttpClient() => BibleFileFetcher.CreateHttpClient();

    /// <summary>The catalogue with, per entry, whether the library already has that translation.</summary>
    public async Task<IReadOnlyList<BibleCatalogStatus>> GetStatusAsync(BibleCatalog? catalog = null, CancellationToken cancellationToken = default)
    {
        catalog ??= BibleCatalog.Default;
        IReadOnlyList<Bible> installed = await _bibles.ListAsync(cancellationToken).ConfigureAwait(false);
        // Ids are compared exactly, as the library does.
        var byId = installed.ToDictionary(b => b.TranslationId, StringComparer.Ordinal);
        return [.. catalog.Translations.Select(e => new BibleCatalogStatus(e, byId.GetValueOrDefault(e.Id)))];
    }

    /// <summary>Downloads one translation and stores it under the entry's id (replacing a translation with that id).</summary>
    /// <exception cref="BibleDownloadException">Download, check or conversion failed; the library is unchanged.</exception>
    public async Task<Bible> InstallAsync(BibleCatalogEntry entry, IProgress<BibleInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var fetcher = new BibleFileFetcher(_http) { TempDirectory = TempDirectory, IdleTimeout = IdleTimeout };
        return await fetcher.UseFileAsync(entry, (file, ct) => ImportFileAsync(_bibles, entry, file, ct), progress, static ex => ex switch
        {
            StorageException => BibleDownloadError.Conversion,
            DbException => BibleDownloadError.Storage,
            _ => null,
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Installs several translations one after another. A failure does not stop the rest; every entry gets a result. Cancellation
    /// stops the batch with <see cref="OperationCanceledException"/>; translations installed before that stay installed.
    /// </summary>
    /// <param name="entries">The translations to install.</param>
    /// <param name="skipInstalled">Skip translations whose id is already in the library (reported as succeeded).</param>
    /// <param name="progress">Progress per translation.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task<IReadOnlyList<BibleInstallResult>> InstallManyAsync(IEnumerable<BibleCatalogEntry> entries, bool skipInstalled = true,
        IProgress<BibleInstallProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var results = new List<BibleInstallResult>();
        foreach (BibleCatalogEntry entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (skipInstalled && await _bibles.GetAsync(entry.Id, cancellationToken).ConfigureAwait(false) is { } existing)
            {
                progress?.Report(new BibleInstallProgress(entry.Id, BibleInstallStage.Done, entry.Bytes, entry.Bytes));
                results.Add(new BibleInstallResult(entry, existing, null));
                continue;
            }

            try
            {
                results.Add(new BibleInstallResult(entry, await InstallAsync(entry, progress, cancellationToken).ConfigureAwait(false), null));
            }
            catch (BibleDownloadException ex)
            {
                results.Add(new BibleInstallResult(entry, null, ex.Message) { Failure = ex });
            }
        }

        return results;
    }

    /// <summary>Converts a file that is already on disk (checked or trusted by the caller) and stores it under the entry's id.</summary>
    internal static async Task<Bible> ImportFileAsync(BibleRepository bibles, BibleCatalogEntry entry, string file, CancellationToken cancellationToken)
    {
        // Stored under the language tag's primary part, which is what the rest of the library uses ("pt-BR" → "pt").
        var bible = new Bible(entry.Id, entry.Name, entry.Language, entry.LicenceNote);
        FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        await using (stream.ConfigureAwait(false))
        {
            if (entry.Format == BibleFileFormat.Zefania)
            {
                return await bibles.ImportZefaniaAsync(stream, bible.TranslationId, bible.Name, bible.Language, bible.LicenceNote, cancellationToken)
                    .ConfigureAwait(false);
            }

            return await bibles.ImportVersesAsync(bible, BibleFileReader.Read(stream, entry.Format), cancellationToken).ConfigureAwait(false);
        }
    }
}
