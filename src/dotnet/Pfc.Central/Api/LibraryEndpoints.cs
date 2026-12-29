// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Pfc.Central.Auth;
using Pfc.Central.Contracts;
using Pfc.Central.Editing;
using Pfc.Central.Resources;
using Pfc.Central.Services;
using Pfc.Domain;

namespace Pfc.Central.Api;

/// <summary>
/// The library API v1 (docs/api.md): songs, services, themes, Bibles and media for other programs, with a personal API key.
/// Changing or deleting asks for the revision that was read (<c>If-Match</c>), so that nobody's work is overwritten unseen.
/// </summary>
internal static class LibraryEndpoints
{
    public const string RateLimit = "api";
    public const string DocumentName = "v1";

    private const long MaxJsonBytes = SyncProtocol.MaxPayloadBytes + 4096L;
    private const int AllItems = 10_000;

    public static void MapLibraryApi(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapOpenApi(LibraryApi.BasePath + "/openapi.json").AllowAnonymous().RequireRateLimiting(RateLimit);

        RouteGroupBuilder api = endpoints.MapGroup(LibraryApi.BasePath).DisableAntiforgery().RequireRateLimiting(RateLimit)
            .RequireAuthorization(Policies.ForApiKey(Policies.LibraryRead)).WithGroupName(DocumentName)
            .AddEndpointFilter(async (context, next) =>
            {
                try
                {
                    object? answer = await next(context);

                    // A value in the address that cannot be read (a date, a number) leaves the call undone with only this status.
                    return answer is EmptyHttpResult && context.HttpContext.Response.StatusCode == StatusCodes.Status400BadRequest
                        ? ApiResults.Error(ErrorCodes.BadRequest, "A value in the address cannot be read. Dates are written as 2027-01-31, numbers with digits only.")
                        : answer;
                }
                catch (CentralException ex)
                {
                    return ApiResults.Error(ex.Code, ex.Message);
                }
            });

        api.MapGet("/me", Me).Produces<ApiMe>().WithTags("Key").WithSummary("The server, the owner of the key and what the key may do");

        RouteGroupBuilder songs = api.MapGroup("/songs").WithTags("Songs");
        songs.MapGet("", ListSongsAsync).Produces<ApiPage<ApiSongSummary>>().WithSummary("List or search songs (title, first line, songbook and number, authors, CCLI number), without lyrics");
        MapItem(songs, ItemKinds.Song, e => Song(e), Policies.LibraryWrite).Produces<ApiSong>();
        MapWrite<SongPayload, ApiSong>(songs, ItemKinds.Song, Policies.LibraryWrite, Song, (song, before, _, _) => Task.FromResult(LibraryApiService.CheckSong(song, before?.Payload<SongPayload>())));

        RouteGroupBuilder themes = api.MapGroup("/themes").WithTags("Themes");
        themes.MapGet("", (string? search, int? page, int? pageSize, LibraryStore store, CancellationToken cancellationToken) =>
                ListAsync(store, ItemKinds.Theme, search, page, pageSize, Item<ThemePayload>, cancellationToken))
            .Produces<ApiPage<ApiItem<ThemePayload>>>().WithSummary("List or search themes");
        MapItem(themes, ItemKinds.Theme, Item<ThemePayload>, Policies.LibraryWrite).Produces<ApiItem<ThemePayload>>();
        MapWrite<ThemePayload, ApiItem<ThemePayload>>(themes, ItemKinds.Theme, Policies.LibraryWrite, Item<ThemePayload>,
            (theme, before, checks, cancellationToken) => checks.CheckThemeAsync(theme, before?.Payload<ThemePayload>(), cancellationToken));

        RouteGroupBuilder services = api.MapGroup("/services").WithTags("Services");
        services.MapGet("", ListServicesAsync).Produces<ApiPage<ApiServiceSummary>>().WithSummary("List or search services by name, date and status, in order of date");
        MapItem(services, ItemKinds.Service, Item<ServicePayload>, Policies.ServicesWrite).Produces<ApiItem<ServicePayload>>();
        MapWrite<ServicePayload, ApiItem<ServicePayload>>(services, ItemKinds.Service, Policies.ServicesWrite, Item<ServicePayload>,
            (service, before, checks, cancellationToken) => checks.CheckServiceAsync(service, before?.Payload<ServicePayload>(), cancellationToken));
        services.MapGet("/{id:guid}/check", CheckServiceAsync).Produces<ApiServiceCheck>().WithSummary("What is missing before the service is ready");
        services.MapPost("/{id:guid}/duplicate", DuplicateServiceAsync).Accepts<ApiDuplicate>("application/json", ApiDocument.AnyType)
            .RequireAuthorization(Policies.ForApiKey(Policies.ServicesWrite))
            .Produces<ApiItem<ServicePayload>>(StatusCodes.Status201Created).WithSummary("Copy a service to another day, as a draft");

        RouteGroupBuilder bibles = api.MapGroup("/bibles").WithTags("Bibles");
        bibles.MapGet("", (string? search, int? page, int? pageSize, LibraryStore store, BlobStore blobs, CancellationToken cancellationToken) =>
                ListFilesAsync<BiblePayload>(store, blobs, ItemKinds.Bible, search, page, pageSize, cancellationToken))
            .Produces<ApiPage<ApiFileItem<BiblePayload>>>().WithSummary("List or search Bibles");
        MapFile<BiblePayload>(bibles, ItemKinds.Bible);
        bibles.MapGet("/{idOrTranslation}/passage", PassageAsync).Produces<ApiPassage>().WithSummary("The verses of a passage, for example ?reference=John 3:16-21; also with the translation id in place of the id");
        bibles.MapPost("", AddBibleAsync).Accepts<Stream>("application/xml", ApiDocument.AnyType).RequireAuthorization(Policies.ForApiKey(Policies.LibraryWrite))
            .Produces<ApiFileItem<BiblePayload>>(StatusCodes.Status201Created).WithSummary("Add a Bible: the Zefania XML file is the body; name and language come from the file when they are left out");
        bibles.MapPut("/{id:guid}", ChangeBibleAsync).Accepts<ApiBibleChange>("application/json", ApiDocument.AnyType).RequireAuthorization(Policies.ForApiKey(Policies.LibraryWrite))
            .Produces<ApiFileItem<BiblePayload>>().WithSummary("Change the name, language, licence note or translation id of a Bible");

        RouteGroupBuilder media = api.MapGroup("/media").WithTags("Media");
        media.MapGet("", (string? search, int? page, int? pageSize, LibraryStore store, BlobStore blobs, CancellationToken cancellationToken) =>
                ListFilesAsync<MediaPayload>(store, blobs, ItemKinds.Media, search, page, pageSize, cancellationToken))
            .Produces<ApiPage<ApiFileItem<MediaPayload>>>().WithSummary("List or search media files by name and tag");
        MapFile<MediaPayload>(media, ItemKinds.Media);
        media.MapPost("", AddMediaAsync).Accepts<Stream>("application/octet-stream", ApiDocument.AnyType).RequireAuthorization(Policies.ForApiKey(Policies.LibraryWrite))
            .Produces<ApiFileItem<MediaPayload>>(StatusCodes.Status201Created).WithSummary("Add a media file: the file is the body, its name goes in ?fileName=, tags in ?tags=a,b");
        media.MapPut("/{id:guid}", ChangeMediaAsync).Accepts<ApiMediaChange>("application/json", ApiDocument.AnyType).RequireAuthorization(Policies.ForApiKey(Policies.LibraryWrite))
            .Produces<ApiFileItem<MediaPayload>>().WithSummary("Change the name or the tags of a media file");

        api.Map("/{**rest}", () => ApiResults.Error(ErrorCodes.NotFound, "There is no such call. See " + LibraryApi.BasePath + "/openapi.json.")).ExcludeFromDescription();
    }

    private static IResult Me(ClaimsPrincipal user, IOptions<CentralOptions> options)
    {
        bool write = user.HasClaim(CentralClaims.CanWrite, "true");
        bool Allowed(string right) => write && RolePermissions.Names(RolePermissions.Table[right]).Any(user.IsInRole);
        return ApiResults.Ok(new ApiMe(
            options.Value.ServerName, LibraryApi.Version, user.Identity!.Name!, user.FindFirstValue(ClaimTypes.GivenName) ?? string.Empty,
            user.FindFirstValue(CentralClaims.ApiKeyName)!,
            user.FindFirstValue(CentralClaims.ValidUntil) is { } end ? DateTimeOffset.FromUnixTimeSeconds(long.Parse(end, CultureInfo.InvariantCulture)) : null,
            Allowed(Policies.LibraryWrite), Allowed(Policies.ServicesWrite), options.Value.MaxBlobBytes));
    }

    private static RouteHandlerBuilder MapItem(RouteGroupBuilder group, string kind, Func<LibraryEntry, object?> shape, string writeRight)
    {
        MapDelete(group, kind, writeRight);
        return group.MapGet("/{id:guid}", async (Guid id, HttpContext context, LibraryStore store) =>
            Answer(context, await FindAsync(store, kind, id, context.RequestAborted), shape)).WithSummary("One " + kind);
    }

    private static void MapDelete(RouteGroupBuilder group, string kind, string writeRight) =>
        group.MapDelete("/{id:guid}", (Guid id, bool? force, [FromHeader(Name = "If-Match")] string? ifMatch, HttpContext context, LibraryStore store, LibraryApiService checks) =>
                DeleteAsync(kind, id, force ?? false, context, store, checks))
            .RequireAuthorization(Policies.ForApiKey(writeRight)).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete a " + kind + "; refused with in_use while a service or theme uses it, unless ?force=true");

    private static void MapFile<T>(RouteGroupBuilder group, string kind)
        where T : class
    {
        MapDelete(group, kind, Policies.LibraryWrite);
        group.MapGet("/{id:guid}", async (Guid id, HttpContext context, LibraryStore store, BlobStore blobs) =>
            {
                LibraryEntry entry = await FindAsync(store, kind, id, context.RequestAborted);
                return await FileAnswerAsync<T>(context, blobs, entry);
            })
            .Produces<ApiFileItem<T>>().WithSummary("One " + kind);
        group.MapGet("/{id:guid}/file", async (Guid id, HttpContext context, LibraryStore store, BlobStore blobs) =>
            {
                LibraryEntry entry = await FindAsync(store, kind, id, context.RequestAborted);
                if (entry.BlobHash is not { } hash || await blobs.GetAsync(hash, context.RequestAborted) is not { } blob)
                {
                    throw NotFound("The file is not on the server.");
                }

                // Always a download: a browser must not run what someone uploaded.
                return Results.File(blobs.OpenRead(hash), blob.ContentType, fileDownloadName: MediaFiles.SafeName(entry.Name),
                    entityTag: new EntityTagHeaderValue($"\"{hash}\""), enableRangeProcessing: true);
            })
            .Produces<Stream>(contentType: "application/octet-stream").WithSummary("Download the file");
    }

    // POST and PUT of the kinds that are only JSON.
    private static void MapWrite<T, TAnswer>(
        RouteGroupBuilder group, string kind, string right, Func<LibraryEntry, object?> shape,
        Func<T, LibraryEntry?, LibraryApiService, CancellationToken, Task<T>> check)
        where T : class
    {
        group.MapPost("", async (HttpContext context, LibraryStore store, LibraryApiService checks) =>
            {
                (T? content, IResult? error) = await ApiBody.ReadAsync<T>(context, MaxJsonBytes, ApiBody.Strict);
                if (content is null)
                {
                    return error!;
                }

                T item = await check(content, null, checks, context.RequestAborted);
                UpsertResult saved = await store.UpsertAsync(kind, null, item, null, Actor(context), cancellationToken: context.RequestAborted);
                return Answer(context, saved.Item!, shape, StatusCodes.Status201Created);
            })
            .Accepts<T>("application/json", ApiDocument.AnyType).RequireAuthorization(Policies.ForApiKey(right)).Produces<TAnswer>(StatusCodes.Status201Created)
            .WithSummary("Add a " + kind);
        group.MapPut("/{id:guid}", async (Guid id, [FromHeader(Name = "If-Match")] string? ifMatch, HttpContext context, LibraryStore store, LibraryApiService checks) =>
            {
                (T? content, IResult? error) = await ApiBody.ReadAsync<T>(context, MaxJsonBytes, ApiBody.Strict);
                if (content is null)
                {
                    return error!;
                }

                (LibraryEntry before, long revision) = await ForChangeAsync(context, store, kind, id);
                T item = await check(content, before, checks, context.RequestAborted);
                return Saved(context, await store.UpsertAsync(kind, id, item, null, Actor(context), revision, context.RequestAborted), shape);
            })
            .Accepts<T>("application/json", ApiDocument.AnyType).RequireAuthorization(Policies.ForApiKey(right)).Produces<TAnswer>()
            .WithSummary("Replace the content of a " + kind);
    }

    private static async Task<IResult> ListSongsAsync(string? search, int? page, int? pageSize, LibraryStore store, CancellationToken cancellationToken) =>
        await ListAsync(store, ItemKinds.Song, search, page, pageSize, e =>
        {
            SongPayload song = e.Payload<SongPayload>()!;
            string first = song.Sections.SelectMany(s => s.Lines).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? string.Empty;
            return new ApiSongSummary(e.Id, e.Revision, song.Title, first, song.Songbook, song.SongbookNumber, song.CcliNumber, song.Language, e.UpdatedAt);
        }, cancellationToken);

    private static async Task<IResult> ListServicesAsync(
        string? search, DateOnly? from, DateOnly? to, string? status, int? page, int? pageSize, LibraryStore store, CancellationToken cancellationToken)
    {
        (int number, int size) = Page(page, pageSize);
        ServiceStatus? wanted = status?.ToUpperInvariant() switch
        {
            null or "" => null,
            "DRAFT" => ServiceStatus.Draft,
            "READY" => ServiceStatus.Ready,
            _ => throw new CentralException(ErrorCodes.BadRequest, "\"status\" is draft or ready."),
        };
        List<ApiServiceSummary> all = [.. (await store.ListAsync(ItemKinds.Service, search, pageSize: AllItems, cancellationToken: cancellationToken)).Items
            .Select(e => (Entry: e, Service: e.Payload<ServicePayload>()!))
            .Where(s => from is null || s.Service.Date >= from)
            .Where(s => to is null || s.Service.Date <= to)
            .Where(s => wanted is null || s.Service.Status == wanted)
            .OrderBy(s => s.Service.Date).ThenBy(s => s.Service.StartTime).ThenBy(s => s.Service.Name, StringComparer.OrdinalIgnoreCase)
            .Select(s => new ApiServiceSummary(s.Entry.Id, s.Entry.Revision, s.Service.Name, s.Service.Date, s.Service.StartTime, s.Service.Status,
                s.Service.Entries.Count, s.Entry.UpdatedAt))];
        return ApiResults.Ok(new ApiPage<ApiServiceSummary>([.. all.Skip((number - 1) * size).Take(size)], number, size, all.Count));
    }

    private static async Task<IResult> CheckServiceAsync(Guid id, LibraryStore store, TimeProvider time, CancellationToken cancellationToken)
    {
        LibraryEntry entry = await FindAsync(store, ItemKinds.Service, id, cancellationToken);
        ServicePayload service = entry.Payload<ServicePayload>()!;
        ServiceReferences references = await ServiceReferences.LoadAsync(store, [service], cancellationToken);
        var text = new UiText(); // The API speaks English, whatever the language of the church.
        List<ApiServiceIssue> issues = [.. ServiceChecker.Check(service, references, DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime), text)
            .Select(i => new ApiServiceIssue(i.Severity switch { IssueSeverity.Problem => "problem", IssueSeverity.Warning => "warning", _ => "info" }, i.Message, i.EntryId))];
        return ApiResults.Ok(new ApiServiceCheck(issues, service.Entries.DistinctBy(e => e.Id).ToDictionary(e => e.Id, e => ServiceText.Describe(e, references, text).Title)));
    }

    private static async Task<IResult> DuplicateServiceAsync(Guid id, HttpContext context, LibraryStore store, TimeProvider time)
    {
        (ApiDuplicate? wanted, IResult? error) = context.Request.ContentLength == 0 || context.Features.Get<IHttpRequestBodyDetectionFeature>() is { CanHaveBody: false }
            ? (new ApiDuplicate(), null)
            : await ApiBody.ReadAsync<ApiDuplicate>(context, MaxJsonBytes, ApiBody.Strict);
        if (wanted is null)
        {
            return error!;
        }

        LibraryEntry source = await FindAsync(store, ItemKinds.Service, id, context.RequestAborted);
        ServicePayload copy = ServiceEditState.Duplicate(source.Payload<ServicePayload>()!, DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime));
        copy = copy with
        {
            Date = wanted.Date ?? copy.Date,
            Name = wanted.Name ?? copy.Name,
            StartTime = wanted.StartTime ?? copy.StartTime,
            Notes = wanted.Notes is null ? copy.Notes : string.IsNullOrWhiteSpace(wanted.Notes) ? null : wanted.Notes,
            People = wanted.People ?? copy.People,
        };
        UpsertResult saved = await store.UpsertAsync(ItemKinds.Service, null, copy, null, Actor(context), cancellationToken: context.RequestAborted);
        context.Response.Headers.Location = $"{LibraryApi.BasePath}/services/{saved.Item!.Id}";
        return Answer(context, saved.Item, Item<ServicePayload>, StatusCodes.Status201Created, located: true);
    }

    private static async Task<IResult> PassageAsync(string idOrTranslation, string? reference, LibraryStore store, BibleFileReader reader, CancellationToken cancellationToken)
    {
        if (!BibleReference.TryParse(reference, out BibleReference? wanted))
        {
            throw new CentralException(ErrorCodes.BadRequest, "\"reference\" cannot be read. Use for example \"John 3:16-21\" or \"Psalm 23\".");
        }

        LibraryEntry? entry = Guid.TryParse(idOrTranslation, out Guid id)
            ? await FindAsync(store, ItemKinds.Bible, id, cancellationToken)
            : (await store.ListAsync(ItemKinds.Bible, pageSize: AllItems, cancellationToken: cancellationToken)).Items
                .FirstOrDefault(e => string.Equals(e.Payload<BiblePayload>()?.TranslationId, idOrTranslation, StringComparison.OrdinalIgnoreCase));
        if (entry?.Payload<BiblePayload>() is not { } bible || entry.BlobHash is not { } hash)
        {
            throw NotFound("There is no such Bible.");
        }

        IReadOnlyList<BibleVerse> verses = await reader.ReadPassageAsync(hash, wanted, cancellationToken);
        return verses.Count == 0
            ? throw NotFound($"{wanted} is not in this Bible.")
            : ApiResults.Ok(new ApiPassage(bible.TranslationId, wanted.ToString(), bible.LicenceNote, [.. verses.Select(v => new ApiVerse(v.Chapter, v.Verse, v.Text))]));
    }

    private static async Task<IResult> AddBibleAsync(
        string translationId, string? name, string? language, string? licenceNote, HttpContext context, LibraryStore store, BlobStore blobs, BibleFileReader reader)
    {
        BlobSaveResult file = await UploadAsync(context, blobs, "application/xml");
        try
        {
            BibleFileInfo info;
            await using (FileStream stored = blobs.OpenRead(file.Blob.Hash))
            {
                info = await reader.InspectAsync(stored, context.RequestAborted);
            }

            LibraryEntry added = await SaveBibleAsync(
                context, store, null, null, file.Blob.Hash, info.VerseCount,
                new ApiBibleChange(translationId, name ?? info.Title ?? translationId, language ?? info.Language, licenceNote ?? info.Rights));
            context.Response.Headers.Location = $"{LibraryApi.BasePath}/bibles/{added.Id}";
            return await FileAnswerAsync<BiblePayload>(context, blobs, added, StatusCodes.Status201Created);
        }
        catch when (file.Created)
        {
            await blobs.DeleteIfUnreferencedAsync(file.Blob.Hash, CancellationToken.None);
            throw;
        }
    }

    private static async Task<IResult> ChangeBibleAsync(
        Guid id, [FromHeader(Name = "If-Match")] string? ifMatch, HttpContext context, LibraryStore store, BlobStore blobs)
    {
        (ApiBibleChange? change, IResult? error) = await ApiBody.ReadAsync<ApiBibleChange>(context, MaxJsonBytes, ApiBody.Strict);
        if (change is null)
        {
            return error!;
        }

        (LibraryEntry before, long revision) = await ForChangeAsync(context, store, ItemKinds.Bible, id);
        return await FileAnswerAsync<BiblePayload>(
            context, blobs, await SaveBibleAsync(context, store, id, revision, before.BlobHash!, before.Payload<BiblePayload>()!.VerseCount, change));
    }

    private static async Task<LibraryEntry> SaveBibleAsync(
        HttpContext context, LibraryStore store, Guid? id, long? revision, string hash, int verses, ApiBibleChange change)
    {
        var form = new BibleForm { TranslationId = change.TranslationId ?? string.Empty, Name = change.Name ?? string.Empty, Language = change.Language ?? string.Empty };
        string? note = string.IsNullOrWhiteSpace(change.LicenceNote) ? null : change.LicenceNote.Trim();
        UpsertResult? saved = null;
        IReadOnlyList<string> problems = await BibleIds.SaveAsync(store, form, id, async () => saved = await store.UpsertAsync(
            ItemKinds.Bible, id, new BiblePayload(form.TranslationId.Trim(), form.Name.Trim(), form.Language.Trim(), note, verses),
            hash, Actor(context), revision, context.RequestAborted), new UiText(), context.RequestAborted);
        return problems.Count > 0
            ? throw new CentralException(ErrorCodes.InvalidPayload, string.Join(" ", problems))
            : saved!.Status == UpsertStatus.Conflict ? throw Changed(saved.Item) : saved.Item!;
    }

    private static async Task<IResult> AddMediaAsync(string fileName, string? tags, HttpContext context, LibraryStore store, BlobStore blobs)
    {
        string name = MediaFiles.SafeName(fileName);
        string contentType = MediaFiles.ContentType(name, context.Request.ContentType);
        BlobSaveResult file = await UploadAsync(context, blobs, contentType);
        string type = MediaFiles.MediaType(contentType);
        (int Width, int Height)? size = null;
        if (type == "image")
        {
            await using FileStream stored = blobs.OpenRead(file.Blob.Hash);
            size = await ImageHeader.ReadSizeAsync(stored, context.RequestAborted);
        }

        UpsertResult saved = await store.UpsertAsync(ItemKinds.Media, null,
            new MediaPayload { FileName = name, MediaType = type, Width = size?.Width, Height = size?.Height, Tags = MediaFiles.Tags(tags) },
            file.Blob.Hash, Actor(context), cancellationToken: context.RequestAborted);
        context.Response.Headers.Location = $"{LibraryApi.BasePath}/media/{saved.Item!.Id}";
        return await FileAnswerAsync<MediaPayload>(context, blobs, saved.Item, StatusCodes.Status201Created);
    }

    private static async Task<IResult> ChangeMediaAsync(
        Guid id, [FromHeader(Name = "If-Match")] string? ifMatch, HttpContext context, LibraryStore store, BlobStore blobs)
    {
        (ApiMediaChange? change, IResult? error) = await ApiBody.ReadAsync<ApiMediaChange>(context, MaxJsonBytes, ApiBody.Strict);
        if (change is null)
        {
            return error!;
        }

        if (string.IsNullOrWhiteSpace(change.FileName) || change.Tags is null || change.Tags.Any(string.IsNullOrWhiteSpace))
        {
            throw new CentralException(ErrorCodes.InvalidPayload, "Give a fileName, and tags that are not empty (an empty list for none).");
        }

        (LibraryEntry before, long revision) = await ForChangeAsync(context, store, ItemKinds.Media, id);
        MediaPayload media = before.Payload<MediaPayload>()!;
        UpsertResult saved = await store.UpsertAsync(ItemKinds.Media, id,
            media with { FileName = MediaFiles.SafeName(change.FileName, Path.GetExtension(media.FileName)), Tags = MediaFiles.Tags(string.Join(',', change.Tags)) },
            before.BlobHash, Actor(context), revision, context.RequestAborted);
        return saved.Status == UpsertStatus.Conflict ? throw Changed(saved.Item) : await FileAnswerAsync<MediaPayload>(context, blobs, saved.Item!);
    }

    private static async Task<IResult> DeleteAsync(string kind, Guid id, bool force, HttpContext context, LibraryStore store, LibraryApiService checks)
    {
        (LibraryEntry entry, long revision) = await ForChangeAsync(context, store, kind, id);
        if (!force && await checks.UsesOfAsync(entry, context.RequestAborted) is { Count: > 0 } uses)
        {
            throw new CentralException(ErrorCodes.InUse, $"\"{entry.Name}\" is used by {string.Join(", ", uses.Take(10))}. Add ?force=true to delete it all the same.");
        }

        UpsertResult result = await store.DeleteAsync(id, Actor(context), revision, context.RequestAborted);
        return result.Status == UpsertStatus.Conflict ? throw Changed(result.Item) : Results.NoContent();
    }

    private static async Task<BlobSaveResult> UploadAsync(HttpContext context, BlobStore blobs, string contentType)
    {
        if (context.Request.ContentLength > blobs.MaxBytes)
        {
            throw new CentralException(ErrorCodes.TooLarge, "The file is too large.");
        }

        ApiBody.SetLimit(context, blobs.MaxBytes + 1);
        try
        {
            BlobSaveResult file = await blobs.SaveAsync(context.Request.Body, null, contentType, blobs.MaxBytes, context.RequestAborted);
            if (file.Blob.Size == 0)
            {
                await blobs.DeleteIfUnreferencedAsync(file.Blob.Hash, context.RequestAborted);
                throw new CentralException(ErrorCodes.BadRequest, "The body is empty; send the file as the body.");
            }

            return file;
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            throw new CentralException(ErrorCodes.TooLarge, "The file is too large.");
        }
    }

    private static async Task<IResult> ListAsync<T>(
        LibraryStore store, string kind, string? search, int? page, int? pageSize, Func<LibraryEntry, T> shape, CancellationToken cancellationToken)
    {
        (int number, int size) = Page(page, pageSize);
        PagedList<LibraryEntry> found = await store.ListAsync(kind, search, number - 1, size, cancellationToken: cancellationToken);
        return ApiResults.Ok(new ApiPage<T>([.. found.Items.Select(shape)], number, size, found.Total));
    }

    private static async Task<IResult> ListFilesAsync<T>(
        LibraryStore store, BlobStore blobs, string kind, string? search, int? page, int? pageSize, CancellationToken cancellationToken)
        where T : class
    {
        (int number, int size) = Page(page, pageSize);
        PagedList<LibraryEntry> found = await store.ListAsync(kind, search, number - 1, size, cancellationToken: cancellationToken);
        var items = new List<ApiFileItem<T>>(found.Items.Count);
        foreach (LibraryEntry entry in found.Items)
        {
            items.Add(await FileItemAsync<T>(blobs, entry, cancellationToken));
        }

        return ApiResults.Ok(new ApiPage<ApiFileItem<T>>(items, number, size, found.Total));
    }

    private static (int Page, int Size) Page(int? page, int? pageSize) =>
        page is < 1 or > 1_000_000 || pageSize is < 1 or > LibraryApi.MaxPageSize
            ? throw new CentralException(ErrorCodes.BadRequest, $"\"page\" starts at 1 and \"pageSize\" is 1 to {LibraryApi.MaxPageSize}.")
            : (page ?? 1, pageSize ?? LibraryApi.DefaultPageSize);

    private static async Task<LibraryEntry> FindAsync(LibraryStore store, string kind, Guid id, CancellationToken cancellationToken) =>
        await store.GetAsync(id, cancellationToken) is { Deleted: false } entry && entry.Kind == kind ? entry : throw NotFound($"There is no such {kind}.");

    // The item and the revision that the caller has read. "*" means: whatever is there now.
    private static async Task<(LibraryEntry Entry, long Revision)> ForChangeAsync(HttpContext context, LibraryStore store, string kind, Guid id)
    {
        LibraryEntry entry = await FindAsync(store, kind, id, context.RequestAborted);
        string wanted = context.Request.Headers.IfMatch.ToString().Trim();
        if (wanted.Length == 0)
        {
            throw new CentralException(ErrorCodes.RevisionRequired, "Send the revision you read as the header If-Match: \"<revision>\", so that a change by someone else is not overwritten.");
        }

        if (wanted == "*")
        {
            return (entry, entry.Revision);
        }

        // A proxy that compresses answers marks the ETag as weak (W/"42"); the revision is the same.
        if (!long.TryParse((wanted.StartsWith("W/", StringComparison.Ordinal) ? wanted[2..] : wanted).Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out long revision))
        {
            throw new CentralException(ErrorCodes.BadRequest, "If-Match holds one revision between quotes, for example \"42\".");
        }

        return revision == entry.Revision ? (entry, revision) : throw Changed(entry);
    }

    private static string Actor(HttpContext context) => $"{context.User.Identity!.Name} (API: {context.User.FindFirstValue(CentralClaims.ApiKeyName)})";

    private static IResult Saved(HttpContext context, UpsertResult result, Func<LibraryEntry, object?> shape) =>
        result.Status == UpsertStatus.Conflict ? throw Changed(result.Item) : Answer(context, result.Item!, shape);

    private static IResult Answer(HttpContext context, LibraryEntry entry, Func<LibraryEntry, object?> shape, int status = StatusCodes.Status200OK, bool located = false)
    {
        context.Response.Headers.ETag = $"\"{entry.Revision.ToString(CultureInfo.InvariantCulture)}\"";
        if (status == StatusCodes.Status201Created && !located)
        {
            context.Response.Headers.Location = $"{context.Request.Path.Value!.TrimEnd('/')}/{entry.Id}";
        }

        return ApiResults.Ok(shape(entry), status);
    }

    private static async Task<IResult> FileAnswerAsync<T>(HttpContext context, BlobStore blobs, LibraryEntry entry, int status = StatusCodes.Status200OK)
        where T : class
    {
        ApiFileItem<T> item = await FileItemAsync<T>(blobs, entry, context.RequestAborted);
        return Answer(context, entry, _ => item, status, located: true);
    }

    private static ApiItem<T> Item<T>(LibraryEntry e)
        where T : class => new(e.Id, e.Revision, e.CreatedAt, e.UpdatedAt, e.UpdatedBy, e.Payload<T>()!);

    private static ApiSong Song(LibraryEntry e)
    {
        SongPayload song = e.Payload<SongPayload>()!;
        return new ApiSong(e.Id, e.Revision, e.CreatedAt, e.UpdatedAt, e.UpdatedBy, [.. song.Sections.Select(s => s.Label)], song);
    }

    private static async Task<ApiFileItem<T>> FileItemAsync<T>(BlobStore blobs, LibraryEntry e, CancellationToken cancellationToken)
        where T : class =>
        new(e.Id, e.Revision, e.CreatedAt, e.UpdatedAt, e.UpdatedBy, e.Payload<T>()!, e.BlobHash is { } hash ? await blobs.GetAsync(hash, cancellationToken) : null);

    private static CentralException NotFound(string message) => new(ErrorCodes.NotFound, message);

    private static CentralException Changed(LibraryEntry? now) => new(
        ErrorCodes.Conflict,
        now is null or { Deleted: true }
            ? "The item was deleted in the meantime."
            : string.Create(CultureInfo.InvariantCulture, $"The item was changed in the meantime by {now.UpdatedBy}; it is at revision {now.Revision}. Read it again and make the change on that."));
}
