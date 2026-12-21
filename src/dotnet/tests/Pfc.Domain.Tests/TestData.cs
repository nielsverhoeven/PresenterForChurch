// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;

namespace Pfc.Domain.Tests;

internal static class TestData
{
    public static SongSection Section(SectionKind kind, int n, params string[] lines) => new(kind, n, lines);

    public static Song SampleSong(int verseLines = 4) => new()
    {
        Id = 7,
        Title = "Placeholder Hymn",
        Authors = ["A. Writer", "B. Composer"],
        Copyright = "2001 Example Publishing",
        CcliNumber = "123456",
        Sections =
        [
            Section(SectionKind.Verse, 1, Enumerable.Range(1, verseLines).Select(i => $"verse one line {i}").ToArray()),
            Section(SectionKind.Chorus, 1, "chorus line a", "chorus line b"),
            Section(SectionKind.Verse, 2, "verse two line 1", "verse two line 2"),
        ],
    };
}
