// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;

namespace Pfc.Central.Contracts;

/// <summary>Constants of sync protocol v1 (design/08-central-server.md).</summary>
public static class SyncProtocol
{
    /// <summary>Protocol version reported by <see cref="ServerInfo.Protocol"/>.</summary>
    public const int Version = 1;

    /// <summary>Base path of every call.</summary>
    public const string BasePath = "/api/sync/v1";

    /// <summary>Default number of items in a page of changes.</summary>
    public const int DefaultPageSize = 200;

    /// <summary>Largest page of changes the server gives.</summary>
    public const int MaxPageSize = 500;

    /// <summary>Largest number of items in one push.</summary>
    public const int MaxPushItems = 100;

    /// <summary>Largest serialised payload of one item, in bytes.</summary>
    public const int MaxPayloadBytes = 1024 * 1024;

    /// <summary>How long an enrolment code is valid.</summary>
    public static readonly TimeSpan EnrolmentCodeLifetime = TimeSpan.FromMinutes(15);
}

/// <summary>The kinds of item the server manages.</summary>
public static class ItemKinds
{
    /// <summary>A song; payload <see cref="SongPayload"/>.</summary>
    public const string Song = "song";

    /// <summary>A theme; payload <see cref="ThemePayload"/>.</summary>
    public const string Theme = "theme";

    /// <summary>A Bible translation; payload <see cref="BiblePayload"/>, with a blob.</summary>
    public const string Bible = "bible";

    /// <summary>A media file; payload <see cref="MediaPayload"/>, with a blob.</summary>
    public const string Media = "media";

    /// <summary>A service; payload <see cref="ServicePayload"/>.</summary>
    public const string Service = "service";

    /// <summary>All kinds, in the order a device applies them (things that are pointed to come first).</summary>
    public static IReadOnlyList<string> All { get; } = [Media, Theme, Song, Bible, Service];

    /// <summary>True for a kind this version knows.</summary>
    public static bool IsKnown(string? kind) => kind is not null && All.Contains(kind);

    /// <summary>True for the kinds a device may send up (CS1, CS7).</summary>
    public static bool IsPushable(string? kind) => kind is Song or Theme or Media;
}

/// <summary>Error codes in <see cref="ApiError.Code"/>.</summary>
public static class ErrorCodes
{
#pragma warning disable CS1591 // the names say it
    public const string InvalidCode = "invalid_code";
    public const string Unauthorized = "unauthorized";
    public const string Forbidden = "forbidden";
    public const string HttpsRequired = "https_required";
    public const string BadRequest = "bad_request";
    public const string NotFound = "not_found";
    public const string TooLarge = "too_large";
    public const string HashMismatch = "hash_mismatch";
    public const string RateLimited = "rate_limited";
    public const string DeleteNotAllowed = "delete_not_allowed";
    public const string KindNotAllowed = "kind_not_allowed";
    public const string InvalidPayload = "invalid_payload";
    public const string BlobMissing = "blob_missing";
    public const string Conflict = "conflict";
    public const string RevisionRequired = "revision_required";
    public const string InUse = "in_use";
#pragma warning restore CS1591
}

/// <summary>An error answer.</summary>
public sealed record ApiError(string Code, string Message);

/// <summary>Body of <c>POST /enrol</c>.</summary>
public sealed record EnrolRequest(string Code, string DeviceName, string? AppVersion = null);

/// <summary>Answer of <c>POST /enrol</c>. The token is given once.</summary>
public sealed record EnrolResponse(string DeviceId, string Token, string ServerId, string ServerName, bool CanWrite);

/// <summary>Answer of <c>GET /info</c>. <see cref="Language"/> is the preferred language of the church (null from a server that has no such setting).</summary>
public sealed record ServerInfo(string ServerId, string ServerName, int Protocol, long LatestRevision, bool CanWrite, long MaxBlobBytes, string? Language = null);

/// <summary>A stored file: lower-case hexadecimal SHA-256, size in bytes and content type.</summary>
public sealed record BlobRef(string Hash, long Size, string ContentType);

/// <summary>The current state of one item. A deleted item has no payload and no blob.</summary>
public sealed record SyncItem(Guid Id, string Kind, long Revision, bool Deleted, string Name, DateTimeOffset UpdatedAt, JsonElement? Payload, BlobRef? Blob);

/// <summary>Answer of <c>GET /changes</c>.</summary>
public sealed record ChangesResponse(string ServerId, IReadOnlyList<SyncItem> Items, long NextCursor, bool HasMore, long LatestRevision);

/// <summary>One item of a push. <see cref="BaseRevision"/> is the revision the device last saw, 0 for a new item.</summary>
public sealed record PushItem(Guid Id, string Kind, long BaseRevision, bool Delete, JsonElement? Payload, string? BlobHash = null);

/// <summary>Body of <c>POST /items</c>.</summary>
/// <param name="Items">The items.</param>
/// <param name="KnowsBlockPictures">The sender keeps the media ids of the pictures in the blocks of a theme. Without it (an older application) a
/// missing id means that the sender did not know it, and the server keeps the one it has.</param>
public sealed record PushRequest(IReadOnlyList<PushItem> Items, bool KnowsBlockPictures = false);

/// <summary>Outcome of one pushed item.</summary>
public enum PushStatus
{
    /// <summary>Stored under a new revision.</summary>
    Accepted,

    /// <summary>The server already has exactly this content.</summary>
    Unchanged,

    /// <summary>The item changed on the server since <see cref="PushItem.BaseRevision"/>; <see cref="PushResult.Current"/> is the server's item.</summary>
    Conflict,

    /// <summary>Refused; <see cref="PushResult.Code"/> and <see cref="PushResult.Message"/> say why.</summary>
    Rejected,
}

/// <summary>Result of one pushed item.</summary>
public sealed record PushResult(Guid Id, PushStatus Status, long Revision, string? Code = null, string? Message = null, SyncItem? Current = null);

/// <summary>Answer of <c>POST /items</c>, one result per item in the same order.</summary>
public sealed record PushResponse(IReadOnlyList<PushResult> Results, long LatestRevision);
