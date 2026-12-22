// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Import;

namespace Pfc.Import.Tests;

/// <summary>The rule for a download that meets a song the library already has; invented placeholder text only.</summary>
public class SongSelectMergeTests
{
    private static Song Existing() => new()
    {
        Id = 42,
        SourceKey = "legacy:7",
        Title = "Old Placeholder Title",
        Authors = ["Old Author"],
        Copyright = "1990 Old Example",
        CcliNumber = "9999001",
        Songbook = "Example Book",
        SongbookNumber = 12,
        Language = "nl",
        Sections = [new SongSection(SectionKind.Verse, 1, ["old line"]), new SongSection(SectionKind.Chorus, 1, ["old chorus"])],
        Arrangements = [new Arrangement("Short", ["V1", "R"]), new Arrangement("With bridge", ["V1", "B"])],
        DefaultArrangement = "Short",
    };

    private static Song Imported(IReadOnlyList<string>? authors = null, string? copyright = "2001 Example Publishing") => new()
    {
        SourceKey = "ccli:9999001",
        Title = "Placeholder Song Title",
        Authors = authors ?? ["A. Writer"],
        Copyright = copyright,
        CcliNumber = "9999001",
        Sections = [new SongSection(SectionKind.Verse, 1, ["new line"]), new SongSection(SectionKind.Chorus, 1, ["new chorus"])],
    };

    [Fact]
    public void The_text_and_credits_come_from_the_download_and_the_rest_stays()
    {
        Song merged = SongSelectMerge.Into(Existing(), Imported());

        Assert.Equal((42L, "legacy:7", "Placeholder Song Title"), (merged.Id, merged.SourceKey, merged.Title));
        Assert.Equal(["A. Writer"], merged.Authors);
        Assert.Equal("2001 Example Publishing", merged.Copyright);
        Assert.Equal(("Example Book", 12, "nl"), (merged.Songbook, merged.SongbookNumber, merged.Language));
        Assert.Equal(["new line"], merged.Sections[0].Lines);
        // "With bridge" names a section the new text does not have.
        Assert.Equal(["Short"], merged.Arrangements.Select(a => a.Name));
        Assert.Equal("Short", merged.DefaultArrangement);
    }

    [Fact]
    public void Credits_the_download_lacks_are_kept_and_a_default_arrangement_that_no_longer_fits_is_dropped()
    {
        Song existing = Existing() with { DefaultArrangement = "With bridge", SourceKey = null };
        Song merged = SongSelectMerge.Into(existing, Imported(authors: [], copyright: null));

        Assert.Equal(["Old Author"], merged.Authors);
        Assert.Equal("1990 Old Example", merged.Copyright);
        Assert.Null(merged.DefaultArrangement);
        Assert.Equal("ccli:9999001", merged.SourceKey);
    }
}
