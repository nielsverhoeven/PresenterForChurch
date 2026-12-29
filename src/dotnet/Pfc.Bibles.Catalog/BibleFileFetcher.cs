// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Security.Cryptography;
using System.Xml;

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
/// <param name="BytesTotal">Size of the file; 0 while it is not known.</param>
public readonly record struct BibleInstallProgress(string TranslationId, BibleInstallStage Stage, long BytesDone, long BytesTotal);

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

    /// <summary>The file states another licence than the catalogue.</summary>
    Licence,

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
/// Downloads the file of a <see cref="BibleCatalogEntry"/>: over HTTPS to a temporary file that must have exactly the size and
/// SHA-256 the catalogue records before anyone gets to read it. A file without a recorded checksum is an archive of eBible.org:
/// it is unpacked, and must agree with its own checksum and with the licence of the entry. What happens with the file is up to the
/// caller: the desktop application stores the verses in its library, the central server stores a file for all computers.
/// </summary>
public sealed class BibleFileFetcher
{
    /// <summary>Upper bound for one Bible file.</summary>
    public const long MaxFileBytes = 64L * 1024 * 1024;

    private readonly HttpClient _http;

    /// <summary>Creates a fetcher.</summary>
    /// <param name="http">HTTP client, owned by the caller; <see cref="CreateHttpClient"/> makes a suitable one.</param>
    public BibleFileFetcher(HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(http);
        _http = http;
    }

    /// <summary>Folder for the temporary download; the system temp folder by default.</summary>
    public string TempDirectory { get; init; } = Path.GetTempPath();

    /// <summary>How long the download may stay without receiving any data before it is given up.</summary>
    internal TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(60);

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

    /// <summary>
    /// Downloads and checks the file, gives its path to <paramref name="use"/> and removes it again. Every failure except
    /// cancellation comes out as a <see cref="BibleDownloadException"/>; <paramref name="translate"/> can name failures of the
    /// caller's own store.
    /// </summary>
    public async Task<T> UseFileAsync<T>(BibleCatalogEntry entry, Func<string, CancellationToken, Task<T>> use,
        IProgress<BibleInstallProgress>? progress = null, Func<Exception, BibleDownloadError?>? translate = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(use);
        string temp = Path.Combine(TempDirectory, "pfc-bible-" + Guid.NewGuid().ToString("N") + ".tmp");
        string unpacked = temp + ".xml";
        try
        {
            await FetchAsync(entry, temp, progress, cancellationToken).ConfigureAwait(false);
            string text = temp;
            if (entry.Sha256 is null)
            {
                text = unpacked;
                await Task.Run(() => EbibleArchive.Extract(entry, temp, unpacked, cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            progress?.Report(new BibleInstallProgress(entry.Id, BibleInstallStage.Importing, entry.Bytes, entry.Bytes));
            T result = await use(text, cancellationToken).ConfigureAwait(false);
            progress?.Report(new BibleInstallProgress(entry.Id, BibleInstallStage.Done, entry.Bytes, entry.Bytes));
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            progress?.Report(new BibleInstallProgress(entry.Id, BibleInstallStage.Failed, 0, entry.Bytes));
            BibleDownloadError? error = ex is BibleDownloadException ? null : translate?.Invoke(ex) ?? ex switch
            {
                HttpRequestException or IOException or OperationCanceledException => BibleDownloadError.Network,
                XmlException or InvalidDataException => BibleDownloadError.Conversion,
                UnauthorizedAccessException => BibleDownloadError.Storage,
                _ => null,
            };
            if (error is null)
            {
                throw;
            }

            string message = error switch
            {
                BibleDownloadError.Conversion => $"The file of {entry.Name} could not be converted: {ex.Message}",
                BibleDownloadError.Storage => $"Storing {entry.Name} failed: {ex.Message}",
                _ => $"Downloading {entry.Name} failed: {ex.Message}",
            };
            throw new BibleDownloadException(error.Value, entry.Name, message, ex.Message, ex);
        }
        finally
        {
            TryDelete(temp);
            TryDelete(unpacked);
        }
    }

    private async Task FetchAsync(BibleCatalogEntry entry, string temp, IProgress<BibleInstallProgress>? progress, CancellationToken ct)
    {
        if (entry.Url.Scheme != Uri.UriSchemeHttps)
        {
            throw new BibleDownloadException(BibleDownloadError.NotHttps, entry.Name, $"{entry.Name}: only HTTPS downloads are allowed.");
        }

        progress?.Report(new BibleInstallProgress(entry.Id, BibleInstallStage.Downloading, 0, entry.Bytes));
        using HttpResponseMessage response = await GetAsync(_http, entry.Url, entry.Name, ct).ConfigureAwait(false);
        long size = entry.Sha256 is null ? response.Content.Headers.ContentLength ?? 0 : entry.Bytes;
        long most = entry.Sha256 is null ? MaxFileBytes : Math.Min(entry.Bytes, MaxFileBytes);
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
                    catch (IOException ex)
                    {
                        // Not to be taken for a failure of the disk, which is an IOException as well.
                        throw new HttpRequestException(ex.Message, ex);
                    }

                    if (read == 0)
                    {
                        break;
                    }

                    total += read;
                    if (total > most)
                    {
                        throw new BibleDownloadException(BibleDownloadError.TooLarge, entry.Name, $"Downloading {entry.Name} failed: the file is larger than the catalogue says.");
                    }

                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    if (total - lastReport >= 256 * 1024)
                    {
                        lastReport = total;
                        progress?.Report(new BibleInstallProgress(entry.Id, BibleInstallStage.Downloading, total, size));
                    }
                }
            }
        }

        progress?.Report(new BibleInstallProgress(entry.Id, BibleInstallStage.Verifying, total, total));
        string actual = Convert.ToHexStringLower(hash.GetHashAndReset());
        if (entry.Sha256 is null)
        {
            if (size > 0 && total != size)
            {
                throw new BibleDownloadException(BibleDownloadError.Mismatch, entry.Name, $"Downloading {entry.Name} failed: the file is not complete.");
            }
        }
        else if (total != entry.Bytes || !string.Equals(actual, entry.Sha256, StringComparison.Ordinal))
        {
            throw new BibleDownloadException(BibleDownloadError.Mismatch, entry.Name, $"Downloading {entry.Name} failed: the file does not match the catalogue (size or checksum).");
        }
    }

    /// <summary>Asks for a file and refuses an error and a redirect to another server.</summary>
    internal static async Task<HttpResponseMessage> GetAsync(HttpClient http, Uri url, string name, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        BibleDownloadException? refused = null;
        if (response.RequestMessage?.RequestUri is { } final
            && (final.Scheme != Uri.UriSchemeHttps || !string.Equals(final.Host, url.Host, StringComparison.OrdinalIgnoreCase)))
        {
            refused = new BibleDownloadException(BibleDownloadError.Redirected, name, $"Downloading {name} failed: redirected to another server.");
        }
        else if (!response.IsSuccessStatusCode)
        {
            refused = new BibleDownloadException(BibleDownloadError.ServerStatus, name,
                $"Downloading {name} failed: the server answered {(int)response.StatusCode}.", ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture));
        }

        if (refused is null)
        {
            return response;
        }

        response.Dispose();
        throw refused;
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
