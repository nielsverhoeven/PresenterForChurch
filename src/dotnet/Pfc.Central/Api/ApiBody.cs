// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;
using Pfc.Central.Contracts;

namespace Pfc.Central.Api;

/// <summary>Reading request bodies with a size limit.</summary>
internal static class ApiBody
{
    /// <summary>
    /// Refuses names the server does not know. A PUT of the library API replaces the whole item, so a mistyped name would
    /// silently empty that field.
    /// </summary>
    public static JsonSerializerOptions Strict { get; } = new(CentralJson.Options) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    /// <summary>The JSON body, or the error to answer with.</summary>
    public static async Task<(T? Value, IResult? Error)> ReadAsync<T>(HttpContext context, long maxBytes, JsonSerializerOptions? options = null)
        where T : class
    {
        IResult tooLarge = ApiResults.Error(ErrorCodes.TooLarge, "The request is too large.");
        if (context.Request.ContentLength > maxBytes)
        {
            return (null, tooLarge);
        }

        SetLimit(context, maxBytes);
        try
        {
            T? value = await JsonSerializer.DeserializeAsync<T>(context.Request.Body, options ?? CentralJson.Options, context.RequestAborted);
            return value is null ? (null, ApiResults.Error(ErrorCodes.BadRequest, "The body is empty.")) : (value, null);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or NotSupportedException)
        {
            string where = ex is JsonException { Path: { Length: > 0 } path } ? $" Look at {path}: a name or value there does not fit." : string.Empty;
            return (null, ApiResults.Error(ErrorCodes.BadRequest, "The body is not valid JSON of this call." + where));
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return (null, tooLarge);
        }
    }

    public static void SetLimit(HttpContext context, long bytes)
    {
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
        {
            feature.MaxRequestBodySize = bytes;
        }
    }
}
