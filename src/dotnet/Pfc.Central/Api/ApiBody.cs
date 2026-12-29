// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Pfc.Central.Contracts;

namespace Pfc.Central.Api;

/// <summary>Reading request bodies with a size limit.</summary>
internal static class ApiBody
{
    /// <summary>The JSON body, or the error to answer with.</summary>
    public static async Task<(T? Value, IResult? Error)> ReadAsync<T>(HttpContext context, long maxBytes)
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
            T? value = await JsonSerializer.DeserializeAsync<T>(context.Request.Body, CentralJson.Options, context.RequestAborted);
            return value is null ? (null, ApiResults.Error(ErrorCodes.BadRequest, "The body is empty.")) : (value, null);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or NotSupportedException)
        {
            return (null, ApiResults.Error(ErrorCodes.BadRequest, "The body is not valid JSON of this call."));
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
