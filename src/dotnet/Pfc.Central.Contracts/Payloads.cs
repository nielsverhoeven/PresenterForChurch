// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;

namespace Pfc.Central.Contracts;

/// <summary>Payload of a <see cref="ItemKinds.Song"/>: a song without its local id and source key.</summary>
public sealed record SongPayload
{
    /// <summary>Title.</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>Authors.</summary>
    public IReadOnlyList<string> Authors { get; init; } = [];

    /// <summary>Copyright line.</summary>
    public string? Copyright { get; init; }

    /// <summary>CCLI song number.</summary>
    public string? CcliNumber { get; init; }

    /// <summary>Songbook name.</summary>
    public string? Songbook { get; init; }

    /// <summary>Number within the songbook.</summary>
    public int? SongbookNumber { get; init; }

    /// <summary>Language code.</summary>
    public string? Language { get; init; }

    /// <summary>Sections in their natural order.</summary>
    public IReadOnlyList<SongSection> Sections { get; init; } = [];

    /// <summary>Additional arrangements.</summary>
    public IReadOnlyList<Arrangement> Arrangements { get; init; } = [];

    /// <summary>Name of the default arrangement.</summary>
    public string? DefaultArrangement { get; init; }

    /// <summary>The payload of a song.</summary>
    public static SongPayload From(Song song)
    {
        ArgumentNullException.ThrowIfNull(song);
        return new SongPayload
        {
            Title = song.Title,
            Authors = song.Authors,
            Copyright = song.Copyright,
            CcliNumber = song.CcliNumber,
            Songbook = song.Songbook,
            SongbookNumber = song.SongbookNumber,
            Language = song.Language,
            Sections = song.Sections,
            Arrangements = song.Arrangements,
            DefaultArrangement = song.DefaultArrangement,
        };
    }

    /// <summary>A song from this payload, keeping the local id and source key of <paramref name="existing"/>.</summary>
    public Song ToSong(Song? existing = null) => new()
    {
        Id = existing?.Id ?? 0,
        SourceKey = existing?.SourceKey,
        Title = Title,
        Authors = Authors,
        Copyright = Copyright,
        CcliNumber = CcliNumber,
        Songbook = Songbook,
        SongbookNumber = SongbookNumber,
        Language = Language,
        Sections = Sections,
        Arrangements = Arrangements,
        DefaultArrangement = DefaultArrangement,
    };
}

/// <summary>
/// Payload of a <see cref="ItemKinds.Theme"/>. <see cref="Theme"/> travels with id 0 and without an image path; the background image is
/// the media item <see cref="BackgroundMediaId"/>.
/// </summary>
public sealed record ThemePayload(Theme Theme, Guid? BackgroundMediaId = null)
{
    /// <summary>The payload of a theme (local id and paths removed).</summary>
    public static ThemePayload From(Theme theme, Guid? backgroundMediaId = null)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return new ThemePayload(ThemeLayout.MapPictures(theme, _ => null) with { Id = 0, BackgroundImagePath = null }, backgroundMediaId);
    }
}

/// <summary>Payload of a <see cref="ItemKinds.Bible"/>; the text is the item's blob.</summary>
/// <param name="TranslationId">Short unique id of the translation.</param>
/// <param name="Name">Display name.</param>
/// <param name="Language">Language code.</param>
/// <param name="LicenceNote">Licence or copyright note.</param>
/// <param name="VerseCount">Number of verses in the file.</param>
/// <param name="Format">Format of the blob.</param>
public sealed record BiblePayload(string TranslationId, string Name, string Language, string? LicenceNote, int VerseCount, string Format = BiblePayload.ZefaniaXml)
{
    /// <summary>The only format of v1.</summary>
    public const string ZefaniaXml = "zefania-xml";
}

/// <summary>Payload of a <see cref="ItemKinds.Media"/>; the file is the item's blob.</summary>
public sealed record MediaPayload
{
    /// <summary>Original file name (no folders).</summary>
    public string FileName { get; init; } = string.Empty;

    /// <summary><c>image</c>, <c>video</c>, <c>audio</c> or <c>other</c>.</summary>
    public string MediaType { get; init; } = "other";

    /// <summary>Width in pixels, for images when known.</summary>
    public int? Width { get; init; }

    /// <summary>Height in pixels, for images when known.</summary>
    public int? Height { get; init; }

    /// <summary>Free tags.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];
}

/// <summary>Status of a central service.</summary>
public enum ServiceStatus
{
    /// <summary>Being prepared; stays on the server.</summary>
    Draft,

    /// <summary>Goes to the applications at their next sync.</summary>
    Ready,
}

/// <summary>Kind of an item in a central service.</summary>
public enum ServiceEntryKind
{
    /// <summary>A song (<see cref="ServiceEntry.SongId"/>).</summary>
    Song,

    /// <summary>A Bible passage (<see cref="ServiceEntry.TranslationId"/>, <see cref="ServiceEntry.Reference"/>).</summary>
    Bible,

    /// <summary>Text slides (<see cref="ServiceEntry.Title"/>, <see cref="ServiceEntry.Slides"/>).</summary>
    Text,

    /// <summary>A media file (<see cref="ServiceEntry.MediaId"/>).</summary>
    Media,
}

/// <summary>One item in the order of a central service. Other items are pointed to by their central id.</summary>
public sealed record ServiceEntry
{
    /// <summary>Id within the service, stable under reordering.</summary>
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>Kind of item.</summary>
    public ServiceEntryKind Kind { get; init; }

    /// <summary>Theme for this item; null = the default theme of the service.</summary>
    public Guid? ThemeId { get; init; }

    /// <summary>Note for the operator.</summary>
    public string? Note { get; init; }

    /// <summary>The song.</summary>
    public Guid? SongId { get; init; }

    /// <summary>Arrangement of the song; null = its default.</summary>
    public string? Arrangement { get; init; }

    /// <summary>Translation of a passage.</summary>
    public string? TranslationId { get; init; }

    /// <summary>The passage in canonical English form, e.g. "John 3:16-21" (<see cref="BibleReference.ToString"/>).</summary>
    public string? Reference { get; init; }

    /// <summary>Title of text slides or of a media item.</summary>
    public string? Title { get; init; }

    /// <summary>Text slides, one entry per slide.</summary>
    public IReadOnlyList<string> Slides { get; init; } = [];

    /// <summary>The media item.</summary>
    public Guid? MediaId { get; init; }
}

/// <summary>Someone's part in a service.</summary>
public sealed record ServicePerson(string Role, string Name);

/// <summary>Payload of a <see cref="ItemKinds.Service"/>.</summary>
public sealed record ServicePayload
{
    /// <summary>Name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Date.</summary>
    public DateOnly Date { get; init; }

    /// <summary>Start time, when set.</summary>
    public TimeOnly? StartTime { get; init; }

    /// <summary>Draft or ready.</summary>
    public ServiceStatus Status { get; init; } = ServiceStatus.Draft;

    /// <summary>Default theme of the service; null = the default theme of the device.</summary>
    public Guid? DefaultThemeId { get; init; }

    /// <summary>Notes for the team.</summary>
    public string? Notes { get; init; }

    /// <summary>Who does what.</summary>
    public IReadOnlyList<ServicePerson> People { get; init; } = [];

    /// <summary>The order of service.</summary>
    public IReadOnlyList<ServiceEntry> Entries { get; init; } = [];
}
