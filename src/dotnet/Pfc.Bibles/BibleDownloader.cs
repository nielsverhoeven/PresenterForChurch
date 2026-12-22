// SPDX-License-Identifier: GPL-3.0-only
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Xml;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Bibles;

/// <summary>What the downloader is doing for one translation.</summary>
public enum BibleInstallStage
{
    /// <summary>Fetching the file.</summary>
    Downloading,

    /// <summary>Checking the SHA-256 of the downloaded file.</summary>
    Verifying,

    /// <summary>Converting and writing the verses into the library.</summary>
    Importing,

    /// <summary>Installed.</summary>
    Done,

    /// <summary>Failed; nothing was changed in the library.</summary>
    Failed,
}

/// <summary>Progress of one translation.</summary>
/// <param name="TranslationId">Catalogue id.</param>
/// <param name="Stage">Current stage.</param>
/// <param name="BytesDone">Bytes downloaded so far.</param>
/// <param name="BytesTotal">Size of the file.</param>
public readonly record struct BibleInstallProgress(string TranslationId, BibleInstallStage Stage, long BytesDone, long BytesTotal);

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

/// <summary>Why a download or conversion failed, so that a user interface can say it in its own language.</summary>
public enum BibleDownloadError
{
    /// <summary>No reason recorded; show the exception's message.</summary>
    Unknown,

    /// <summary>The download address is not HTTPS.</summary>
    NotHttps,

    /// <summary>The server answered with an error; the detail is the status code.</summary>
    ServerStatus,

    /// <summary>The download was redirected to another server.</summary>
    Redirected,

    /// <summary>The server stopped sending data.</summary>
    Stalled,

    /// <summary>The file is larger than the catalogue says.</summary>
    TooLarge,

    /// <summary>The size or SHA-256 does not match the catalogue.</summary>
    Mismatch,

    /// <summary>The network or the temporary file failed; the detail is the technical message.</summary>
    Network,

    /// <summary>The file could not be converted; the detail is the technical message.</summary>
    Conversion,

    /// <summary>The library could not be written; the detail is the technical message.</summary>
    Storage,
}

/// <summary>
/// A download or conversion that failed. The message is in English and fit to show to the operator; <see cref="Error"/> with
/// <see cref="TranslationName"/> and <see cref="Detail"/> lets a user interface say the same in another language.
/// </summary>
public sealed class BibleDownloadException : Exception
{
    /// <summary>Creates the exception.</summary>
    public BibleDownloadException()
    {
    }

    /// <summary>Creates the exception.</summary>
    public BibleDownloadException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    public BibleDownloadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    internal BibleDownloadException(BibleDownloadError error, string translationName, string message, string? detail = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Error = error;
        TranslationName = translationName;
        Detail = detail;
    }

    /// <summary>Why it failed.</summary>
    public BibleDownloadError Error { get; }

    /// <summary>Name of the translation, or null when no reason was recorded.</summary>
    public string? TranslationName { get; }

    /// <summary>Technical detail (HTTP status code, inner exception message), or null.</summary>
    public string? Detail { get; }
}

/// <summary>
/// Downloads translations of the <see cref="BibleCatalog"/> and stores them in the PfC library. A file is fetched over HTTPS to a
/// temporary file, must have exactly the size and SHA-256 the catalogue records, and is only then converted and written in one
/// transaction: a failed or cancelled install leaves the library as it was. Network and disk work run off the caller's thread;
/// never call this from the cue path.
/// </summary>
public sealed class BibleDownloader
{
    /// <summary>Upper bound for one Bible file.</summary>
    public const long MaxFileBytes = 64L * 1024 * 1024;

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

    /// <summary>An HTTP client for Bible downloads: no cookies, at most five redirects, a neutral user agent.</summary>
    public static HttpClient CreateHttpClient()
    {
#pragma warning disable CA2000 // The HttpClient owns and disposes the handler.
        var handler = new SocketsHttpHandler { UseCookies = false, MaxAutomaticRedirections = 5, ConnectTimeout = TimeSpan.FromSeconds(20) };
#pragma warning restore CA2000
        var client = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(60) }; // until the headers arrive
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PresenterForChurch-BibleDownload/1");
        return client;
    }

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
        string temp = Path.Combine(TempDirectory, "pfc-bible-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await DownloadAsync(entry, temp, progress, cancellationToken).ConfigureAwait(false);
            progress?.Report(new BibleInstallProgress(entry.Id, BibleInstallStage.Importing, entry.Bytes, entry.Bytes));
            Bible bible = await ImportFileAsync(_bibles, entry, temp, cancellationToken).ConfigureAwait(false);
            progress?.Report(new BibleInstallProgress(entry.Id, BibleInstallStage.Done, entry.Bytes, entry.Bytes));
            return bible;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            progress?.Report(new BibleInstallProgress(entry.Id, BibleInstallStage.Failed, 0, entry.Bytes));
            throw ex switch
            {
                BibleDownloadException => ex,
                HttpRequestException or IOException or OperationCanceledException =>
                    new BibleDownloadException(BibleDownloadError.Network, entry.Name, $"Downloading {entry.Name} failed: {ex.Message}", ex.Message, ex),
                XmlException or StorageException or InvalidDataException =>
                    new BibleDownloadException(BibleDownloadError.Conversion, entry.Name, $"The file of {entry.Name} could not be converted: {ex.Message}", ex.Message, ex),
                DbException or UnauthorizedAccessException =>
                    new BibleDownloadException(BibleDownloadError.Storage, entry.Name, $"Storing {entry.Name} failed: {ex.Message}", ex.Message, ex),
                _ => ex,
            };
        }
        finally
        {
            TryDelete(temp);
        }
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

    private async Task DownloadAsync(BibleCatalogEntry entry, string temp, IProgress<BibleInstallProgress>? progress, CancellationToken ct)
    {
        if (entry.Url.Scheme != Uri.UriSchemeHttps)
        {
            throw new BibleDownloadException(BibleDownloadError.NotHttps, entry.Name, $"{entry.Name}: only HTTPS downloads are allowed.");
        }

        progress?.Report(new BibleInstallProgress(entry.Id, BibleInstallStage.Downloading, 0, entry.Bytes));
        using var request = new HttpRequestMessage(HttpMethod.Get, entry.Url);
        using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new BibleDownloadException(BibleDownloadError.ServerStatus, entry.Name,
                $"Downloading {entry.Name} failed: the server answered {(int)response.StatusCode}.",
                ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture));
        }

        if (response.RequestMessage?.RequestUri is { } final
            && (final.Scheme != Uri.UriSchemeHttps || !string.Equals(final.Host, entry.Url.Host, StringComparison.OrdinalIgnoreCase)))
        {
            throw new BibleDownloadException(BibleDownloadError.Redirected, entry.Name, $"Downloading {entry.Name} failed: redirected to another server.");
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Stream body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using (body.ConfigureAwait(false))
        {
            FileStream file = new(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous);
            await using (file.ConfigureAwait(false))
            {
                byte[] buffer = new byte[1 << 16];
                long lastReport = 0;
                while (true)
                {
                    int read;
                    idle.CancelAfter(IdleTimeout);
                    try
                    {
                        read = await body.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new BibleDownloadException(BibleDownloadError.Stalled, entry.Name, $"Downloading {entry.Name} failed: the server stopped sending data.");
                    }

                    if (read == 0)
                    {
                        break;
                    }

                    total += read;
                    if (total > entry.Bytes || total > MaxFileBytes)
                    {
                        throw new BibleDownloadException(BibleDownloadError.TooLarge, entry.Name, $"Downloading {entry.Name} failed: the file is larger than the catalogue says.");
                    }

                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    if (total - lastReport >= 256 * 1024)
                    {
                        lastReport = total;
                        progress?.Report(new BibleInstallProgress(entry.Id, BibleInstallStage.Downloading, total, entry.Bytes));
                    }
                }
            }
        }

        progress?.Report(new BibleInstallProgress(entry.Id, BibleInstallStage.Verifying, total, entry.Bytes));
        string actual = Convert.ToHexStringLower(hash.GetHashAndReset());
        if (total != entry.Bytes || !string.Equals(actual, entry.Sha256, StringComparison.Ordinal))
        {
            throw new BibleDownloadException(BibleDownloadError.Mismatch, entry.Name, $"Downloading {entry.Name} failed: the file does not match the catalogue (size or checksum).");
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // best effort; the file is in the temp folder
        }
        catch (UnauthorizedAccessException)
        {
            // best effort
        }
    }
}
