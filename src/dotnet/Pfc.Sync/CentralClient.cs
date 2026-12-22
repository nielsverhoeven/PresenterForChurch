// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Pfc.Central.Contracts;

namespace Pfc.Sync;

/// <summary><see cref="ICentralApi"/> over HTTP.</summary>
public sealed class CentralClient : ICentralApi
{
    /// <summary>How long a JSON call may take.</summary>
    public static readonly TimeSpan JsonTimeout = TimeSpan.FromSeconds(30);

    /// <summary>A file transfer is given up when no byte moved for this long (also while waiting for the answer).</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>The largest JSON answer that is read.</summary>
    public long MaxJsonBytes { get; init; } = 64 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly Uri _base;
    private readonly string? _token;

    /// <summary>Creates a client. The <paramref name="http"/> client must not have been used yet (its time limit is switched off).</summary>
    /// <param name="http">Transport; owned by the caller.</param>
    /// <param name="serverUrl">Server address, checked with <see cref="CentralUrl"/>.</param>
    /// <param name="token">Device token; null before enrolment.</param>
    public CentralClient(HttpClient http, Uri serverUrl, string? token = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(serverUrl);
        if (!CentralUrl.TryNormalize(serverUrl.AbsoluteUri, out Uri? url))
        {
            throw new ArgumentException("The address must start with https:// (http:// only for this computer).", nameof(serverUrl));
        }

        _http = http;
        _http.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
        _base = url;
        _token = token;
    }

    /// <inheritdoc />
    public Task<EnrolResponse> EnrolAsync(EnrolRequest request, CancellationToken cancellationToken = default) =>
        JsonAsync<EnrolResponse>(() => Request(HttpMethod.Post, "enrol", JsonContent.Create(request, options: CentralJson.Options)), cancellationToken);

    /// <inheritdoc />
    public Task<ServerInfo> GetInfoAsync(CancellationToken cancellationToken = default) =>
        JsonAsync<ServerInfo>(() => Request(HttpMethod.Get, "info"), cancellationToken);

    /// <inheritdoc />
    public Task<ChangesResponse> GetChangesAsync(long since, int limit, CancellationToken cancellationToken = default) =>
        JsonAsync<ChangesResponse>(() => Request(HttpMethod.Get, string.Create(CultureInfo.InvariantCulture, $"changes?since={since}&limit={limit}")), cancellationToken);

    /// <inheritdoc />
    public Task<ChangesResponse> GetChangesAsync(long since, int limit, IReadOnlyList<string> kinds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        string filter = string.Join(',', kinds.Select(Uri.EscapeDataString));
        return JsonAsync<ChangesResponse>(() => Request(HttpMethod.Get, string.Create(CultureInfo.InvariantCulture, $"changes?since={since}&limit={limit}&kinds={filter}")), cancellationToken);
    }

    /// <inheritdoc />
    public Task<PushResponse> PushAsync(PushRequest request, CancellationToken cancellationToken = default) =>
        JsonAsync<PushResponse>(() => Request(HttpMethod.Post, "items", JsonContent.Create(request, options: CentralJson.Options)), cancellationToken);

    /// <inheritdoc />
    public async Task UploadBlobAsync(string hash, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        RequireHash(hash);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        idle.CancelAfter(IdleTimeout);
        var body = new WatchedContent(content, idle, IdleTimeout);
        body.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        using HttpRequestMessage request = Request(HttpMethod.Put, "blobs/" + hash, body);
        try
        {
            using HttpResponseMessage response = await SendAsync(request, idle.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (idle.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw Stalled(ex);
        }
    }

    /// <inheritdoc />
    public async Task DownloadBlobAsync(BlobRef blob, string destinationPath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(blob);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        RequireHash(blob.Hash);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        idle.CancelAfter(IdleTimeout);
        using HttpRequestMessage request = Request(HttpMethod.Get, "blobs/" + blob.Hash);
        HttpResponseMessage answer;
        try
        {
            answer = await SendAsync(request, idle.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (idle.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw Stalled(ex);
        }

        using HttpResponseMessage response = answer;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destinationPath))!);
        string temp = destinationPath + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            await using (Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                while (true)
                {
                    int n;
                    try
                    {
                        idle.CancelAfter(IdleTimeout);
                        n = await source.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (idle.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                    {
                        throw Stalled(ex);
                    }
                    catch (Exception ex) when (ex is IOException or HttpRequestException)
                    {
                        throw new CentralApiException(CentralApiException.Unreachable, "The connection was lost while downloading.", null, ex);
                    }

                    if (n == 0)
                    {
                        break;
                    }

                    total += n;
                    if (total > blob.Size)
                    {
                        break;
                    }

                    sha.AppendData(buffer, 0, n);
                    await target.WriteAsync(buffer.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
                }
            }

            if (total != blob.Size || Convert.ToHexStringLower(sha.GetHashAndReset()) != blob.Hash)
            {
                throw new CentralApiException(ErrorCodes.HashMismatch, "The downloaded file is not the file the server announced.", response.StatusCode);
            }

            File.Move(temp, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    /// <summary>True for a lower-case hexadecimal SHA-256 (which is then safe to use in a file name).</summary>
    internal static bool IsHash(string? hash) => hash is { Length: 64 } && hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static void RequireHash(string hash)
    {
        if (!IsHash(hash))
        {
            throw new CentralApiException(ErrorCodes.HashMismatch, "Not a SHA-256 hash.");
        }
    }

    private HttpRequestMessage Request(HttpMethod method, string relative, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, new Uri(_base, SyncProtocol.BasePath.TrimStart('/') + "/" + relative)) { Content = content };
        if (_token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        }

        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("pfc-sync", typeof(CentralClient).Assembly.GetName().Version?.ToString(3) ?? "0"));
        return request;
    }

    private async Task<T> JsonAsync<T>(Func<HttpRequestMessage> create, CancellationToken cancellationToken)
        where T : class
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(JsonTimeout);
        try
        {
            using HttpRequestMessage request = create();
            using HttpResponseMessage response = await SendAsync(request, limit.Token).ConfigureAwait(false);
            using MemoryStream json = await ReadLimitedAsync(response, limit.Token).ConfigureAwait(false);
            T? value = await JsonSerializer.DeserializeAsync<T>(json, CentralJson.Options, limit.Token).ConfigureAwait(false);
            return value ?? throw new CentralApiException("http_error", "The server gave an empty answer.", response.StatusCode);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new CentralApiException(CentralApiException.Timeout, "The server did not answer in time.", null, ex);
        }
        catch (JsonException ex)
        {
            throw new CentralApiException("http_error", "The server's answer could not be read. Is this a PfC Central server?", null, ex);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            throw new CentralApiException(CentralApiException.Unreachable, "The connection to the server was lost.", null, ex);
        }
    }

    private static CentralApiException Stalled(Exception inner) =>
        new(CentralApiException.Timeout, "The file transfer stopped: nothing was received or sent for too long.", null, inner);

    private async Task<MemoryStream> ReadLimitedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var copy = new MemoryStream();
        await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[81920];
        int n;
        while ((n = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (copy.Length + n > MaxJsonBytes)
            {
                throw new CentralApiException(ErrorCodes.TooLarge, "The server's answer is too large.", response.StatusCode);
            }

            copy.Write(buffer, 0, n);
        }

        copy.Position = 0;
        return copy;
    }

    /// <summary>A file as request body that restarts the idle time limit after every chunk that was taken.</summary>
    private sealed class WatchedContent(Stream source, CancellationTokenSource idle, TimeSpan limit) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => CopyAsync(stream, idle.Token);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
            CopyAsync(stream, cancellationToken);

        private async Task CopyAsync(Stream target, CancellationToken cancellationToken)
        {
            var buffer = new byte[81920];
            int n;
            while ((n = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                idle.CancelAfter(limit);
                using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, idle.Token);
                await target.WriteAsync(buffer.AsMemory(0, n), both.Token).ConfigureAwait(false);
            }

            idle.CancelAfter(limit);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = source.CanSeek ? source.Length - source.Position : 0;
            return source.CanSeek;
        }
    }

    /// <summary>Sends and returns a successful response; everything else becomes a <see cref="CentralApiException"/>.</summary>
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new CentralApiException(CentralApiException.Unreachable, "The server cannot be reached: " + ex.Message, null, ex);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            ApiError? error = null;
            try
            {
                error = await response.Content.ReadFromJsonAsync<ApiError>(CentralJson.Options, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is JsonException or IOException or HttpRequestException or NotSupportedException)
            {
                // Not an ApiError (a proxy page, say): the status says enough.
            }

            string code = error?.Code ?? response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => ErrorCodes.Unauthorized,
                HttpStatusCode.Forbidden => ErrorCodes.Forbidden,
                HttpStatusCode.NotFound => ErrorCodes.NotFound,
                HttpStatusCode.RequestEntityTooLarge => ErrorCodes.TooLarge,
                HttpStatusCode.TooManyRequests => ErrorCodes.RateLimited,
                _ => "http_error",
            };
            throw new CentralApiException(code, error?.Message ?? string.Create(CultureInfo.InvariantCulture, $"The server answered {(int)response.StatusCode}."), response.StatusCode);
        }
    }
}
