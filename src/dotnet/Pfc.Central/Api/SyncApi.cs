// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Pfc.Central.Auth;
using Pfc.Central.Contracts;
using Pfc.Central.Services;
using Pfc.Domain;

namespace Pfc.Central.Api;

/// <summary>Sync protocol v1 (design/08-central-server.md).</summary>
internal static partial class SyncApi
{
    public const string EnrolRateLimit = "enrol";

    // Room for a full push of items of the largest size, plus the envelope.
    private const long MaxPushBytes = SyncProtocol.MaxPushItems * (SyncProtocol.MaxPayloadBytes + 4096L);
    private const long MaxEnrolBytes = 4096;

    public static void MapSyncApi(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder api = endpoints.MapGroup(SyncProtocol.BasePath);
        api.MapPost("/enrol", EnrolAsync).AllowAnonymous().RequireRateLimiting(EnrolRateLimit).DisableAntiforgery();
        api.MapGet("/info", InfoAsync).RequireAuthorization(Policies.Device);
        api.MapGet("/changes", ChangesAsync).RequireAuthorization(Policies.Device);
        api.MapGet("/blobs/{hash}", GetBlobAsync).RequireAuthorization(Policies.Device);
        api.MapPut("/blobs/{hash}", PutBlobAsync).RequireAuthorization(Policies.DeviceWrite).DisableAntiforgery();
        api.MapPost("/items", PushAsync).RequireAuthorization(Policies.DeviceWrite).DisableAntiforgery();
    }

    private static async Task<IResult> EnrolAsync(HttpContext context, DeviceService devices, LibraryStore store, IOptions<CentralOptions> options)
    {
        (EnrolRequest? request, IResult? error) = await ReadAsync<EnrolRequest>(context, MaxEnrolBytes);
        if (request is null)
        {
            return error!;
        }

        try
        {
            EnrolledDevice? device = await devices.EnrolAsync(request.Code, request.DeviceName, request.AppVersion, context.RequestAborted);
            return device is null
                ? ApiResults.Error(ErrorCodes.InvalidCode, "The enrolment code is not valid.")
                : ApiResults.Ok(new EnrolResponse(device.DeviceId, device.Token, await store.ServerIdAsync(context.RequestAborted), options.Value.ServerName, device.CanWrite));
        }
        catch (CentralException ex)
        {
            return ApiResults.Error(ex.Code, ex.Message);
        }
    }

    private static async Task<IResult> InfoAsync(HttpContext context, LibraryStore store, LanguageService languages, IOptions<CentralOptions> options) =>
        ApiResults.Ok(new ServerInfo(
            await store.ServerIdAsync(context.RequestAborted),
            options.Value.ServerName,
            SyncProtocol.Version,
            await store.LatestRevisionAsync(context.RequestAborted),
            context.User.HasClaim(CentralClaims.CanWrite, "true"),
            options.Value.MaxBlobBytes,
            await languages.GetPreferredAsync(context.RequestAborted)));

    private static async Task<IResult> ChangesAsync(HttpContext context, LibraryStore store)
    {
        IQueryCollection query = context.Request.Query;
        long since = 0;
        int limit = SyncProtocol.DefaultPageSize;
        if ((query.ContainsKey("since") && !long.TryParse(query["since"], NumberStyles.None, CultureInfo.InvariantCulture, out since))
            || (query.ContainsKey("limit") && (!int.TryParse(query["limit"], NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit < 1)))
        {
            return ApiResults.Error(ErrorCodes.BadRequest, "\"since\" is a number from 0 and \"limit\" a number from 1.");
        }

        string kinds = query["kinds"].ToString();
        List<string>? wanted = string.IsNullOrWhiteSpace(kinds)
            ? null
            : [.. kinds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(k => ItemKinds.IsKnown(k))];
        return ApiResults.Ok(await store.GetChangesAsync(since, limit, wanted, context.RequestAborted));
    }

    private static async Task<IResult> GetBlobAsync(string hash, HttpContext context, BlobStore blobs)
    {
        BlobRef? blob = await blobs.GetAsync(hash, context.RequestAborted);
        if (blob is null || !await blobs.IsInUseAsync(hash, context.RequestAborted))
        {
            return ApiResults.Error(ErrorCodes.NotFound, "There is no such file.");
        }

        return Results.File(blobs.OpenRead(hash), blob.ContentType, entityTag: new EntityTagHeaderValue($"\"{blob.Hash}\""), enableRangeProcessing: true);
    }

    private static async Task<IResult> PutBlobAsync(string hash, HttpContext context, BlobStore blobs)
    {
        if (!BlobStore.IsHash(hash))
        {
            return ApiResults.Error(ErrorCodes.BadRequest, "A file is addressed by 64 lower-case hexadecimal characters.");
        }

        IResult tooLarge = ApiResults.Error(ErrorCodes.TooLarge, "The file is too large.");
        if (context.Request.ContentLength > blobs.MaxBytes)
        {
            return tooLarge;
        }

        // One byte more than the limit, so that the store is the one that says "too large".
        SetBodyLimit(context, blobs.MaxBytes + 1);
        string contentType = MediaTypeHeaderValue.TryParse(context.Request.ContentType, out MediaTypeHeaderValue? parsed) && parsed.MediaType.Length <= 100
            ? parsed.MediaType.ToString()
            : "application/octet-stream";
        try
        {
            BlobSaveResult result = await blobs.SaveAsync(context.Request.Body, hash, contentType, blobs.MaxBytes, context.RequestAborted);
            return ApiResults.Ok(result.Blob, result.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK);
        }
        catch (CentralException ex)
        {
            return ApiResults.Error(ex.Code, ex.Message);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return tooLarge;
        }
    }

    private static async Task<IResult> PushAsync(HttpContext context, LibraryStore store, ILoggerFactory loggers)
    {
        (JsonDocument? body, IResult? error) = await ReadAsync<JsonDocument>(context, MaxPushBytes);
        if (body is null)
        {
            return error!;
        }

        using (body)
        {
            if (body.RootElement.ValueKind != JsonValueKind.Object
                || !body.RootElement.TryGetProperty("items", out JsonElement items)
                || items.ValueKind != JsonValueKind.Array)
            {
                return ApiResults.Error(ErrorCodes.BadRequest, "The body is {\"items\": [...]}.");
            }

            if (items.GetArrayLength() > SyncProtocol.MaxPushItems)
            {
                return ApiResults.Error(ErrorCodes.TooLarge, $"At most {SyncProtocol.MaxPushItems} items per call.");
            }

            bool knowsPictures = body.RootElement.TryGetProperty("knowsBlockPictures", out JsonElement knows) && knows.ValueKind == JsonValueKind.True;
            string actor = "device:" + context.User.FindFirstValue(ClaimTypes.Name);
            var results = new List<PushResult>(items.GetArrayLength());
            foreach (JsonElement element in items.EnumerateArray())
            {
                // Each item on its own: a bad one never fails the others.
                PushItem? item = CentralJson.Read<PushItem>(element);
                if (item is null)
                {
                    Guid id = element.ValueKind == JsonValueKind.Object && element.TryGetProperty("id", out JsonElement value)
                        && value.ValueKind == JsonValueKind.String && value.TryGetGuid(out Guid g) ? g : Guid.Empty;
                    results.Add(Rejected(id, ErrorCodes.BadRequest, "The item cannot be read."));
                    continue;
                }

                try
                {
                    results.Add(await PushOneAsync(store, item, knowsPictures, actor, context.RequestAborted));
                }
                catch (CentralException ex)
                {
                    results.Add(Rejected(item.Id, ex.Code, ex.Message));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogPushFailed(loggers.CreateLogger(typeof(SyncApi)), ex, item.Id);
                    results.Add(Rejected(item.Id, ErrorCodes.BadRequest, "The item could not be stored."));
                }
            }

            return ApiResults.Ok(new PushResponse(results, await store.LatestRevisionAsync(context.RequestAborted)));
        }
    }

    private static async Task<PushResult> PushOneAsync(LibraryStore store, PushItem item, bool knowsPictures, string actor, CancellationToken cancellationToken)
    {
        if (!ItemKinds.IsPushable(item.Kind))
        {
            return Rejected(item.Id, ErrorCodes.KindNotAllowed, "A device cannot send this kind of item.");
        }

        if (item.Delete)
        {
            return Rejected(item.Id, ErrorCodes.DeleteNotAllowed, "Deleting is done in the web interface.");
        }

        if (item.Id == Guid.Empty || item.BaseRevision < 0)
        {
            return Rejected(item.Id, ErrorCodes.BadRequest, "An item needs an id and a base revision from 0.");
        }

        object payload = Payloads.Parse(item.Kind, item.Payload);
        if (payload is ThemePayload sent && !(knowsPictures && sent.Theme.Blocks is not null)
            && await store.GetAsync(item.Id, cancellationToken) is { Kind: ItemKinds.Theme, Deleted: false } stored
            && stored.Payload<ThemePayload>() is { Theme.Blocks: not null } known)
        {
            if (sent.Theme.Blocks is null)
            {
                // Only a version from before the blocks sends this: it dropped the layout when it received the theme.
                return Rejected(item.Id, ErrorCodes.InvalidPayload, "This theme has a layout with blocks. Update the application on this computer to change it.");
            }

            payload = sent with { Theme = WithKnownPictures(sent.Theme, known.Theme) };
        }

        UpsertResult result = await store.UpsertAsync(item.Kind, item.Id, payload, item.BlobHash, actor, item.BaseRevision, cancellationToken);
        return result switch
        {
            { Status: UpsertStatus.Saved, Item: { } saved } => new PushResult(item.Id, PushStatus.Accepted, saved.Revision),
            { Status: UpsertStatus.Unchanged, Item: { } same } => new PushResult(item.Id, PushStatus.Unchanged, same.Revision),
            { Item: { } current } => new PushResult(
                item.Id, PushStatus.Conflict, current.Revision, Current: await store.ToSyncItemAsync(current, cancellationToken)),
            _ => Rejected(item.Id, ErrorCodes.NotFound, "The server does not have this item; send it as new (base revision 0)."),
        };
    }

    /// <summary>The first version with blocks dropped the media ids of their pictures when it received the theme: they are put back.</summary>
    private static Theme WithKnownPictures(Theme sent, Theme known)
    {
        var pictures = ThemeLayout.AllBlocks(known).Where(b => b.MediaId is not null).DistinctBy(b => b.Id).ToDictionary(b => b.Id, b => b.MediaId);
        return ThemeLayout.MapBlocks(sent, b => b is { Content: ThemeBlockContent.Picture, MediaId: null } ? b with { MediaId = pictures.GetValueOrDefault(b.Id) } : b);
    }

    private static PushResult Rejected(Guid id, string code, string message) => new(id, PushStatus.Rejected, 0, code, message);

    private static void SetBodyLimit(HttpContext context, long bytes)
    {
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
        {
            feature.MaxRequestBodySize = bytes;
        }
    }

    private static async Task<(T? Value, IResult? Error)> ReadAsync<T>(HttpContext context, long maxBytes)
        where T : class
    {
        IResult tooLarge = ApiResults.Error(ErrorCodes.TooLarge, "The request is too large.");
        if (context.Request.ContentLength > maxBytes)
        {
            return (null, tooLarge);
        }

        SetBodyLimit(context, maxBytes);
        try
        {
            T? value = await JsonSerializer.DeserializeAsync<T>(context.Request.Body, CentralJson.Options, context.RequestAborted);
            return value is null ? (null, ApiResults.Error(ErrorCodes.BadRequest, "The body is empty.")) : (value, null);
        }
        catch (JsonException)
        {
            return (null, ApiResults.Error(ErrorCodes.BadRequest, "The body is not valid JSON of this call."));
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return (null, tooLarge);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A pushed item {Id} could not be stored.")]
    private static partial void LogPushFailed(ILogger logger, Exception exception, Guid id);
}
