// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using Pfc.Central.Contracts;
using Pfc.Domain;

namespace Pfc.Central.Mcp.Tools;

// What the tools take and give. Values that can be missing are settable properties, not constructor parameters: only
// then does the output schema leave them out of "required", as the answers do.

/// <summary>Part of a song.</summary>
internal sealed record SongSectionView
{
    [Description("verse, chorus, preChorus, bridge, intro, ending or other")]
    public required SectionKind Kind { get; init; }

    [Description("1 for the first of its kind. When adding: leave out to count on from the previous one")]
    public int? Number { get; init; }

    [Description("Name of a section of kind other")]
    public string? Name { get; init; }

    [Description("Label for arrangements (V1, R, B, ...). Only in answers")]
    public string? Label { get; init; }

    [Description("The lyrics, one line per line. The application divides them over slides by number of lines; empty lines are dropped")]
    public required string Text { get; init; }
}

/// <summary>A song with its lyrics.</summary>
internal sealed record SongView
{
    public required Guid SongId { get; init; }

    [Description("Give this back when you change or delete the song")]
    public required long Revision { get; init; }

    public required string Title { get; init; }
    public required IReadOnlyList<string> Authors { get; init; }
    public string? Copyright { get; init; }
    public string? CcliNumber { get; init; }
    public string? Songbook { get; init; }
    public int? SongbookNumber { get; init; }
    public string? Language { get; init; }
    public required IReadOnlyList<SongSectionView> Sections { get; init; }

    [Description("Other orders of the sections, by label")]
    public required IReadOnlyList<Arrangement> Arrangements { get; init; }

    public string? DefaultArrangement { get; init; }
    public required DateTimeOffset UpdatedAt { get; init; }
    public required string UpdatedBy { get; init; }

    public static SongView From(ApiSong song) => new()
    {
        SongId = song.Id,
        Revision = song.Revision,
        Title = song.Content.Title,
        Authors = song.Content.Authors,
        Copyright = song.Content.Copyright,
        CcliNumber = song.Content.CcliNumber,
        Songbook = song.Content.Songbook,
        SongbookNumber = song.Content.SongbookNumber,
        Language = song.Content.Language,
        Sections = [.. song.Content.Sections.Select(s => new SongSectionView { Kind = s.Kind, Number = s.Number, Name = s.CustomName, Label = s.Label, Text = string.Join('\n', s.Lines) })],
        Arrangements = song.Content.Arrangements,
        DefaultArrangement = song.Content.DefaultArrangement,
        UpdatedAt = song.UpdatedAt,
        UpdatedBy = song.UpdatedBy,
    };

    /// <summary>Sections as the library stores them; a missing number counts on within its kind.</summary>
    public static IReadOnlyList<SongSection> ToSections(IEnumerable<SongSectionView> sections)
    {
        var last = new Dictionary<SectionKind, int>();
        var result = new List<SongSection>();
        foreach (SongSectionView section in sections)
        {
            int number = section.Number ?? last.GetValueOrDefault(section.Kind) + 1;
            last[section.Kind] = number;
            result.Add(new SongSection(section.Kind, number, section.Text.ReplaceLineEndings("\n").Trim('\n').Split('\n'), string.IsNullOrWhiteSpace(section.Name) ? null : section.Name.Trim()));
        }

        return result;
    }
}

/// <summary>A song in a list.</summary>
internal sealed record SongRow
{
    public required Guid SongId { get; init; }
    public required string Title { get; init; }
    public string? FirstLine { get; init; }
    public string? Songbook { get; init; }
    public int? SongbookNumber { get; init; }
    public string? CcliNumber { get; init; }
    public string? Language { get; init; }
}

/// <summary>A page of songs.</summary>
internal sealed record SongList([property: Description("Songs found in all, over all pages")] int Total, int Page, bool HasMore, IReadOnlyList<SongRow> Songs);

/// <summary>A service in a list.</summary>
internal sealed record ServiceRow
{
    public required Guid ServiceId { get; init; }
    public required string Name { get; init; }
    public required DateOnly Date { get; init; }
    public string? StartTime { get; init; }
    public required ServiceStatus Status { get; init; }
    public required int ItemCount { get; init; }
}

/// <summary>A page of services.</summary>
internal sealed record ServiceList(int Total, int Page, bool HasMore, IReadOnlyList<ServiceRow> Services);

/// <summary>One item in the order of a service.</summary>
internal sealed record ServiceItemView
{
    [Description("Place in the order; the first is 1")]
    public required int Position { get; init; }

    [Description("Stays the same when the order changes")]
    public required string ItemId { get; init; }

    public required ServiceEntryKind Kind { get; init; }

    [Description("Title to show for this item")]
    public required string Title { get; init; }

    public Guid? SongId { get; init; }
    public string? Arrangement { get; init; }
    public string? TranslationId { get; init; }
    public string? Reference { get; init; }

    [Description("Text slides, one string per slide")]
    public IReadOnlyList<string>? Slides { get; init; }

    public Guid? MediaId { get; init; }
    public Guid? ThemeId { get; init; }

    [Description("Note for the operator")]
    public string? Note { get; init; }
}

/// <summary>An item to add to a service.</summary>
internal sealed record ServiceItemInput
{
    [Description("song (songId), bible (translationId and reference), text (title and slides) or media (mediaId)")]
    public required ServiceEntryKind Kind { get; init; }

    [Description("Song, from central_search_songs")]
    public Guid? SongId { get; init; }

    [Description("Arrangement of the song; leave out for its default")]
    public string? Arrangement { get; init; }

    [Description("Translation, from central_list_bibles")]
    public string? TranslationId { get; init; }

    [Description("Passage, for example \"John 3:16-21\"")]
    public string? Reference { get; init; }

    [Description("Title of text slides, or a title of your own for a media item")]
    public string? Title { get; init; }

    [Description("Text slides, one string per slide")]
    public IReadOnlyList<string>? Slides { get; init; }

    [Description("File, from central_search_media")]
    public Guid? MediaId { get; init; }

    [Description("Theme for this item only, from central_list_themes")]
    public Guid? ThemeId { get; init; }

    [Description("Note for the operator")]
    public string? Note { get; init; }
}

/// <summary>Something to look at before the service is ready.</summary>
internal sealed record ServiceFinding
{
    [Description("problem, warning or info")]
    public required string Severity { get; init; }

    public required string Message { get; init; }
    public string? ItemId { get; init; }
}

/// <summary>A service with its order.</summary>
internal sealed record ServiceView
{
    public required Guid ServiceId { get; init; }
    public required long Revision { get; init; }
    public required string Name { get; init; }
    public required DateOnly Date { get; init; }
    public string? StartTime { get; init; }

    [Description("draft: stays on the server. ready: goes to the presentation application at its next sync")]
    public required ServiceStatus Status { get; init; }

    public string? Notes { get; init; }
    public required IReadOnlyList<ServicePerson> People { get; init; }
    public Guid? DefaultThemeId { get; init; }
    public required IReadOnlyList<ServiceItemView> Items { get; init; }

    [Description("What is missing or worth a look")]
    public required IReadOnlyList<ServiceFinding> Findings { get; init; }

    public required DateTimeOffset UpdatedAt { get; init; }
    public required string UpdatedBy { get; init; }
}

internal sealed record BibleRow
{
    public required string TranslationId { get; init; }
    public required string Name { get; init; }
    public required string Language { get; init; }
    public string? LicenceNote { get; init; }
}

internal sealed record BibleList(IReadOnlyList<BibleRow> Bibles);

internal sealed record PassageView
{
    public required string TranslationId { get; init; }

    [Description("The passage as services store it")]
    public required string Reference { get; init; }

    public string? LicenceNote { get; init; }
    public required IReadOnlyList<ApiVerse> Verses { get; init; }
}

internal sealed record ThemeRow(Guid ThemeId, string Name);

internal sealed record ThemeList(IReadOnlyList<ThemeRow> Themes);

internal sealed record MediaRow(Guid MediaId, string FileName, string MediaType, IReadOnlyList<string> Tags);

internal sealed record MediaList(int Total, int Page, bool HasMore, IReadOnlyList<MediaRow> Media);

internal sealed record StatusView
{
    public required string ServerName { get; init; }
    public required string Address { get; init; }

    [Description("Whose API key this is")]
    public required string Account { get; init; }

    public required string KeyName { get; init; }
    public DateTimeOffset? KeyExpiresAt { get; init; }

    [Description("May add, change and delete songs")]
    public required bool CanWriteSongs { get; init; }

    [Description("May add, change and delete services")]
    public required bool CanWriteServices { get; init; }
}

internal sealed record Deleted(bool IsDeleted, string Message);
