// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Central.Contracts;

/// <summary>Constants of the library API v1 (docs/api.md): the API for other programs, opened with a personal API key.</summary>
public static class LibraryApi
{
    /// <summary>Version reported by <see cref="ApiMe.ApiVersion"/>.</summary>
    public const int Version = 1;

    /// <summary>Base path of every call.</summary>
    public const string BasePath = "/api/v1";

    /// <summary>How every API key starts, so that people and secret scanners recognise one.</summary>
    public const string KeyPrefix = "pfc_";

    /// <summary>Default number of items on a page.</summary>
    public const int DefaultPageSize = 50;

    /// <summary>Largest page.</summary>
    public const int MaxPageSize = 200;
}

/// <summary>Answer of <c>GET /me</c>: the server, whose key this is and what it may do.</summary>
public sealed record ApiMe(
    string ServerName, int ApiVersion, string Email, string DisplayName, string KeyName, DateTimeOffset? KeyExpiresAt,
    bool CanWriteLibrary, bool CanWriteServices, long MaxFileBytes);

/// <summary>One page of a list. <see cref="Page"/> starts at 1; <see cref="Total"/> counts the whole list.</summary>
public sealed record ApiPage<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);

/// <summary>One item with its content. <see cref="Revision"/> is also the <c>ETag</c>; send it back as <c>If-Match</c> to change the item.</summary>
public sealed record ApiItem<T>(Guid Id, long Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, string UpdatedBy, T Content);

/// <summary>A song. <see cref="SectionLabels"/> has the label of every section (V1, R, B, ...), in the order of the sections; arrangements use these.</summary>
public sealed record ApiSong(
    Guid Id, long Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, string UpdatedBy, IReadOnlyList<string> SectionLabels, SongPayload Content);

/// <summary>A song in a list: without its lyrics.</summary>
public sealed record ApiSongSummary(
    Guid Id, long Revision, string Title, string FirstLine, string? Songbook, int? SongbookNumber, string? CcliNumber, string? Language, DateTimeOffset UpdatedAt);

/// <summary>A service in a list: without its order.</summary>
public sealed record ApiServiceSummary(
    Guid Id, long Revision, string Name, DateOnly Date, TimeOnly? StartTime, ServiceStatus Status, int EntryCount, DateTimeOffset UpdatedAt);

/// <summary>A media file or a Bible with its file.</summary>
public sealed record ApiFileItem<T>(
    Guid Id, long Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, string UpdatedBy, T Content, BlobRef? File);

/// <summary>What may be changed of a media file. The extension of the file name stays.</summary>
public sealed record ApiMediaChange(string FileName, IReadOnlyList<string> Tags);

/// <summary>What may be changed of a Bible.</summary>
public sealed record ApiBibleChange(string TranslationId, string Name, string Language, string? LicenceNote = null);

/// <summary>One verse.</summary>
public sealed record ApiVerse(int Chapter, int Verse, string Text);

/// <summary>Answer of <c>GET /bibles/{id}/passage</c>. <see cref="Reference"/> is the form that services store.</summary>
public sealed record ApiPassage(string TranslationId, string Reference, string? LicenceNote, IReadOnlyList<ApiVerse> Verses);

/// <summary>
/// Body of <c>POST /services/{id}/duplicate</c>. What is left out is as in the original, except the date: the next same day of the week.
/// Empty notes and an empty list of people start without them.
/// </summary>
public sealed record ApiDuplicate(
    DateOnly? Date = null, string? Name = null, TimeOnly? StartTime = null, string? Notes = null, IReadOnlyList<ServicePerson>? People = null);

/// <summary>Answer of <c>GET /services/{id}/check</c>: what to look at, and the title of every entry by its id.</summary>
public sealed record ApiServiceCheck(IReadOnlyList<ApiServiceIssue> Issues, IReadOnlyDictionary<string, string> Titles);

/// <summary>One finding of <c>GET /services/{id}/check</c>: <c>problem</c>, <c>warning</c> or <c>info</c>.</summary>
public sealed record ApiServiceIssue(string Severity, string Message, string? EntryId);
