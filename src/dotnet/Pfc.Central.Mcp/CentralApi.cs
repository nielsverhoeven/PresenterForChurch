// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ModelContextProtocol;
using Pfc.Central.Contracts;

namespace Pfc.Central.Mcp;

/// <summary>The item was changed by someone else since it was read.</summary>
internal sealed class ChangedException(string message) : McpException(message);

/// <summary>
/// Calls to the library API of PfC Central. Every failure becomes an <see cref="McpException"/> with a sentence that helps the
/// assistant or its user further; those messages reach the client, so they never hold the key.
/// </summary>
internal sealed class CentralApi(HttpClient http, McpSettings settings, IHttpContextAccessor contexts)
{
    /// <summary>Where the tools were asked for less than everything: the largest page of the API.</summary>
    public const int MaxPageSize = LibraryApi.MaxPageSize;

    public Task<T> GetAsync<T>(string path, CancellationToken cancellationToken) =>
        SendAsync<T>(HttpMethod.Get, path, null, null, cancellationToken);

    /// <summary>The answer, or null when there is no such item.</summary>
    public async Task<T?> FindAsync<T>(string path, CancellationToken cancellationToken)
        where T : class
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Get, path, null, null, cancellationToken);
        return response.StatusCode == HttpStatusCode.NotFound ? null : await ReadAsync<T>(response, cancellationToken);
    }

    public Task<T> PostAsync<T>(string path, object body, CancellationToken cancellationToken) =>
        SendAsync<T>(HttpMethod.Post, path, body, null, cancellationToken);

    /// <summary>Replaces an item, only if it still has <paramref name="revision"/>.</summary>
    public Task<T> PutAsync<T>(string path, object body, long revision, CancellationToken cancellationToken) =>
        SendAsync<T>(HttpMethod.Put, path, body, revision, cancellationToken);

    public async Task DeleteAsync(string path, long revision, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Delete, path, null, revision, cancellationToken);
        await CheckAsync(response, cancellationToken);
    }

    /// <summary>A path with the parameters that have a value.</summary>
    public static string Query(string path, params (string Name, object? Value)[] parameters)
    {
        string query = string.Join('&', parameters
            .Select(p => (p.Name, Value: p.Value switch
            {
                null or "" => null,
                DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                IFormattable value => value.ToString(null, CultureInfo.InvariantCulture),
                { } value => value.ToString(),
            }))
            .Where(p => p.Value is not null)
            .Select(p => $"{p.Name}={Uri.EscapeDataString(p.Value!)}"));
        return query.Length == 0 ? path : $"{path}?{query}";
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, long? revision, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendAsync(method, path, body, revision, cancellationToken);
        return await ReadAsync<T>(response, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, long? revision, CancellationToken cancellationToken)
    {
        var address = new Uri(settings.CentralUrl.ToString().TrimEnd('/') + LibraryApi.BasePath + path);
        using var request = new HttpRequestMessage(method, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey ?? ClientKey.Of(contexts.HttpContext)
            ?? throw new McpException("Send an API key of PfC Central with the request (Authorization: Bearer pfc_...)."));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: CentralJson.Options);
        }

        if (revision is { } known)
        {
            request.Headers.IfMatch.Add(new EntityTagHeaderValue(string.Create(CultureInfo.InvariantCulture, $"\"{known}\"")));
        }

        try
        {
            return await http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new McpException($"The PfC Central server cannot be reached ({ex.HttpRequestError}). Check {McpSettings.UrlVariable} and whether the server runs.", ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new McpException("The PfC Central server did not answer in time. Try again.", ex);
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await CheckAsync(response, cancellationToken);
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(CentralJson.Options, cancellationToken) ?? throw new JsonException();
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or FormatException)
        {
            throw new McpException($"The answer of the server is not that of a PfC Central library API. Check {McpSettings.UrlVariable}, and whether both sides have the same version.", ex);
        }
    }

    private static async Task CheckAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        if ((int)response.StatusCode is >= 300 and < 400)
        {
            throw new McpException($"The server sends its callers to another address. Set {McpSettings.UrlVariable} to the final https:// address of PfC Central.");
        }

        ApiError? error = null;
        try
        {
            error = await response.Content.ReadFromJsonAsync<ApiError>(CentralJson.Options, cancellationToken);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or FormatException)
        {
            // Not an answer of PfC Central: a proxy in between, or an older server without the API.
        }

        throw error switch
        {
            { Code: ErrorCodes.Conflict } => new ChangedException("Someone changed this item since it was read. Read it again and repeat the change with the new revision."),
            { Code: ErrorCodes.Unauthorized } => new McpException("The API key is not accepted: it has ended, was revoked, or its account is closed. Make a new one in PfC Central under API keys."),
            { Code: ErrorCodes.Forbidden } => new McpException("This API key may not do that. It may be a read-only key, or its owner misses the role for it (library editor for songs, service planner for services)."),
            { Message.Length: > 0 } => new McpException(error.Message),
            _ => new McpException(string.Create(CultureInfo.InvariantCulture,
                $"The server answered with status {(int)response.StatusCode}, not as a PfC Central library API. Check {McpSettings.UrlVariable}, and whether the server is up to date.")),
        };
    }
}

/// <summary>The API key a client of the HTTP transport sends.</summary>
internal static class ClientKey
{
    public static string? Of(HttpContext? context) =>
        AuthenticationHeaderValue.TryParse(context?.Request.Headers.Authorization.ToString(), out AuthenticationHeaderValue? header)
        && string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
        && header.Parameter is { } key && key.StartsWith(LibraryApi.KeyPrefix, StringComparison.Ordinal)
            ? key
            : null;
}
