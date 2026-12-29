// SPDX-License-Identifier: GPL-3.0-only
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Pfc.Bibles;
using Pfc.Central.Contracts;
using Pfc.Central.Resources;
using Pfc.Domain;

namespace Pfc.Central.Services;

/// <summary>A translation of the catalogue and the Bible with that id in the central library, or null.</summary>
public sealed record BibleDownloadStatus(BibleCatalogEntry Entry, LibraryEntry? Installed);

/// <summary>
/// Puts translations of the catalogue of <c>Pfc.Bibles.Catalog</c> into the central library. Catalogue, download, check and
/// conversion are the code of the desktop application; here the result becomes a Zefania file, the one format that the
/// computers get, so an uploaded and a downloaded Bible are the same to them.
/// </summary>
public sealed class BibleDownloadService(LibraryStore store, BlobStore blobs, BibleFileReader reader, TimeProvider time, ILogger<BibleDownloadService> logger) : IDisposable
{
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly Lock _httpLock = new();
    private readonly SemaphoreSlim _listLock = new(1, 1);
    private HttpClient? _http;
    private (BibleCatalog Catalog, DateTimeOffset RefreshAt)? _ebible;
    private (CentralException Error, long Number)? _listFailure;
    private long _listCalls;

    /// <summary>The built-in catalogue; tests put a synthetic one here.</summary>
    public BibleCatalog Catalog { get; set; } = BibleCatalog.Default;

    /// <summary>Makes the HTTP client for the downloads; tests put a fake server here.</summary>
    public Func<HttpClient> HttpFactory { get; set; } = BibleFileFetcher.CreateHttpClient;

    public void Dispose()
    {
        _http?.Dispose();
        _oneAtATime.Dispose();
        _listLock.Dispose();
    }

    /// <summary>The live list of eBible.org, fetched at most twice a day. When it cannot be refreshed, the last one stays in use.</summary>
    /// <exception cref="CentralException">The list could not be fetched.</exception>
    public async Task<BibleCatalog> EbibleAsync(CancellationToken cancellationToken = default)
    {
        long call = Interlocked.Increment(ref _listCalls);
        await _listLock.WaitAsync(cancellationToken);
        try
        {
            if (_ebible is { } known && time.GetUtcNow() < known.RefreshAt)
            {
                return known.Catalog;
            }

            // Who was waiting during an attempt that failed gets that answer, instead of each trying in turn.
            if (_ebible is null && _listFailure is { } failure && call <= failure.Number)
            {
                throw failure.Error;
            }

            try
            {
                BibleCatalog fetched = await EbibleCatalog.FetchAsync(Http(), cancellationToken);
                _ebible = (fetched, time.GetUtcNow() + TimeSpan.FromHours(12));
                return fetched;
            }
            catch (BibleDownloadException ex)
            {
                CentralException error = Failed(EbibleCatalog.SourceName, ex, Explain(EbibleCatalog.SourceName, EbibleCatalog.ListUrl, ex));
                if (_ebible is { } last)
                {
                    _ebible = (last.Catalog, time.GetUtcNow() + TimeSpan.FromMinutes(15));
                    return last.Catalog;
                }

                _listFailure = (error, Interlocked.Read(ref _listCalls));
                throw error;
            }
        }
        finally
        {
            _listLock.Release();
        }
    }

    /// <summary>A catalogue (the built-in one by default) with what is in the library. Touches no network.</summary>
    public async Task<IReadOnlyList<BibleDownloadStatus>> GetStatusAsync(BibleCatalog? catalog = null, CancellationToken cancellationToken = default)
    {
        Dictionary<string, LibraryEntry> byId = await InstalledAsync(cancellationToken);
        return [.. (catalog ?? Catalog).Translations.Select(e => new BibleDownloadStatus(e, byId.GetValueOrDefault(e.Id)))];
    }

    /// <summary>
    /// Downloads one translation into the library. A Bible that is there under the same translation id stays as it is and is
    /// returned.
    /// </summary>
    /// <exception cref="CentralException">The download, the check or the conversion failed; the library is unchanged.</exception>
    public async Task<LibraryEntry> InstallAsync(BibleCatalogEntry entry, string actor, IProgress<BibleInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        try
        {
            if ((await InstalledAsync(cancellationToken)).TryGetValue(entry.Id, out LibraryEntry? existing))
            {
                return existing;
            }

            var fetcher = new BibleFileFetcher(Http()) { TempDirectory = blobs.CreateTempFolder() };
            return await fetcher.UseFileAsync(entry, (file, ct) => StoreAsync(entry, file, actor, ct), progress, cancellationToken: cancellationToken);
        }
        catch (BibleDownloadException ex)
        {
            throw Failed(entry.Id, ex, Explain(entry.Name, entry.Url, ex));
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException or IOException or UnauthorizedAccessException)
        {
            throw Failed(entry.Id, ex, NotStored(entry.Name));
        }
    }

    private CentralException Failed(string id, Exception ex, CentralException refusal)
    {
#pragma warning disable CA1848 // rare
        logger.LogWarning(ex, "Downloading the Bible {Id} failed", id);
#pragma warning restore CA1848
        return refusal;
    }

    private static CentralException NotStored(string name) => CentralException.Refused(ErrorCodes.BadRequest, "Bibles.Error.NotStored", name);

    // The person at the page often is not the one who runs the server: say on which side the fault is.
    private static CentralException Explain(string name, Uri url, BibleDownloadException ex) => ex.InnerException switch
    {
        HttpRequestException or HttpIOException or OperationCanceledException =>
            CentralException.Refused(ErrorCodes.BadRequest, "Bibles.Error.Unreachable", url.Host, ex.Detail),
        IOException or UnauthorizedAccessException => NotStored(name),
        _ when BibleTexts.ErrorKey(ex.Error) is { } key => CentralException.Refused(ErrorCodes.BadRequest, key, name, ex.Detail),
        _ => new CentralException(ex.Message, ex),
    };

    // One at a time: a translation is held in memory while it is converted.
    private async Task<LibraryEntry> StoreAsync(BibleCatalogEntry entry, string file, string actor, CancellationToken cancellationToken)
    {
        await _oneAtATime.WaitAsync(cancellationToken);
        try
        {
            // Someone else can have added it during the download.
            return (await InstalledAsync(cancellationToken)).GetValueOrDefault(entry.Id) ?? await StoreCoreAsync(entry, file, actor, cancellationToken);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private async Task<LibraryEntry> StoreCoreAsync(BibleCatalogEntry entry, string file, string actor, CancellationToken cancellationToken)
    {
        string zefania = file;
        try
        {
            if (entry.Format != BibleFileFormat.Zefania)
            {
                zefania = file + ".xml";
                await Task.Run(() => Convert(entry, file, zefania, cancellationToken), cancellationToken);
            }

            BlobSaveResult saved;
            await using (var content = new FileStream(zefania, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
            {
                saved = await blobs.SaveAsync(content, null, "application/xml", blobs.MaxBytes, cancellationToken);
            }

            try
            {
                BibleFileInfo info;
                await using (FileStream stored = blobs.OpenRead(saved.Blob.Hash))
                {
                    info = await reader.InspectAsync(stored, cancellationToken);
                }

                var payload = new BiblePayload(entry.Id, entry.Name, BaseLanguage(entry), entry.LicenceNote, info.VerseCount);
                return (await store.UpsertAsync(ItemKinds.Bible, null, payload, saved.Blob.Hash, actor, cancellationToken: cancellationToken)).Item!;
            }
            catch when (saved.Created)
            {
                await blobs.DeleteIfUnreferencedAsync(saved.Blob.Hash, CancellationToken.None);
                throw;
            }
        }
        finally
        {
            if (zefania != file)
            {
                File.Delete(zefania);
            }
        }
    }

    private static void Convert(BibleCatalogEntry entry, string from, string to, CancellationToken cancellationToken)
    {
        using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan);
        using var target = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920);
        var bible = new Bible(entry.Id, entry.Name, BaseLanguage(entry), entry.LicenceNote);
        ZefaniaWriter.Write(target, bible, Bibles.BibleFileReader.Read(source, entry.Format), cancellationToken);
    }

    // The primary part of the tag, as the library of the application stores it ("pt-BR" becomes "pt").
    private static string BaseLanguage(BibleCatalogEntry entry) => entry.Language.Split('-')[0];

    private async Task<Dictionary<string, LibraryEntry>> InstalledAsync(CancellationToken cancellationToken)
    {
        PagedList<LibraryEntry> bibles = await store.ListAsync(ItemKinds.Bible, pageSize: int.MaxValue, cancellationToken: cancellationToken);
        var byId = new Dictionary<string, LibraryEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (LibraryEntry item in bibles.Items)
        {
            if (item.Payload<BiblePayload>() is { } bible)
            {
                byId.TryAdd(bible.TranslationId.Trim(), item);
            }
        }

        return byId;
    }

    private HttpClient Http()
    {
        lock (_httpLock)
        {
            return _http ??= HttpFactory();
        }
    }
}
