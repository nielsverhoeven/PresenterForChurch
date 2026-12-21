// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text.Json.Serialization;

namespace Pfc.Domain;

/// <summary>Kind of a song section.</summary>
public enum SectionKind
{
    Verse,
    Chorus,
    Bridge,
    PreChorus,
    Ending,
    Intro,
    Other,
}

/// <summary>One section of a song (a verse, the chorus, ...). <see cref="Label"/> is unique within a song.</summary>
/// <param name="Kind">Kind of section.</param>
/// <param name="Number">Number within the kind (1-based). Choruses and bridges use 1 for the first one.</param>
/// <param name="Lines">The text lines of the section.</param>
/// <param name="CustomName">Display label for <see cref="SectionKind.Other"/> sections.</param>
public sealed record SongSection(SectionKind Kind, int Number, IReadOnlyList<string> Lines, string? CustomName = null)
{
    /// <summary>Short label used on slides and in arrangements: V1, R, R2, B, PC, E, I, or the custom name.</summary>
    [JsonIgnore]
    public string Label => LabelFor(Kind, Number, CustomName);

    /// <summary>Builds the label for a kind and number.</summary>
    public static string LabelFor(SectionKind kind, int number, string? customName = null)
    {
        string suffix = number > 1 ? number.ToString(CultureInfo.InvariantCulture) : string.Empty;
        return kind switch
        {
            SectionKind.Verse => "V" + Math.Max(1, number).ToString(CultureInfo.InvariantCulture),
            SectionKind.Chorus => "R" + suffix,
            SectionKind.Bridge => "B" + suffix,
            SectionKind.PreChorus => "PC" + suffix,
            SectionKind.Ending => "E" + suffix,
            SectionKind.Intro => "I" + suffix,
            _ => string.IsNullOrWhiteSpace(customName) ? "O" + suffix : customName,
        };
    }
}

/// <summary>A named, ordered list of section labels.</summary>
public sealed record Arrangement(string Name, IReadOnlyList<string> SectionLabels);

/// <summary>A song in the library.</summary>
public sealed record Song
{
    /// <summary>Database id; 0 when not yet stored.</summary>
    public long Id { get; init; }

    /// <summary>Title.</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>Authors (writers, composers).</summary>
    public IReadOnlyList<string> Authors { get; init; } = [];

    /// <summary>Copyright line without the leading symbol.</summary>
    public string? Copyright { get; init; }

    /// <summary>CCLI song number.</summary>
    public string? CcliNumber { get; init; }

    /// <summary>Songbook name, e.g. "Psalm".</summary>
    public string? Songbook { get; init; }

    /// <summary>Number within the songbook.</summary>
    public int? SongbookNumber { get; init; }

    /// <summary>Language code (nl, en, ...).</summary>
    public string? Language { get; init; }

    /// <summary>Sections in their natural order.</summary>
    public IReadOnlyList<SongSection> Sections { get; init; } = [];

    /// <summary>Additional arrangements.</summary>
    public IReadOnlyList<Arrangement> Arrangements { get; init; } = [];

    /// <summary>Name of the arrangement used when a service item does not choose one; null = sections in order.</summary>
    public string? DefaultArrangement { get; init; }

    /// <summary>Key of the system this song was imported from (idempotent re-import); null for native songs.</summary>
    public string? SourceKey { get; init; }

    /// <summary>The sections in order of the given arrangement (null or unknown name = the default arrangement).</summary>
    public IReadOnlyList<SongSection> ResolveSections(string? arrangementName = null)
    {
        string? name = arrangementName ?? DefaultArrangement;
        Arrangement? arrangement = name is null
            ? null
            : Arrangements.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
        if (arrangement is null)
        {
            return Sections;
        }

        var result = new List<SongSection>(arrangement.SectionLabels.Count);
        foreach (string label in arrangement.SectionLabels)
        {
            SongSection? section = Sections.FirstOrDefault(s => string.Equals(s.Label, label, StringComparison.OrdinalIgnoreCase));
            if (section is not null)
            {
                result.Add(section);
            }
        }

        return result;
    }

    /// <summary>First non-empty lyric line (used for search and the library list).</summary>
    [JsonIgnore]
    public string FirstLine => Sections.SelectMany(s => s.Lines).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? string.Empty;
}
