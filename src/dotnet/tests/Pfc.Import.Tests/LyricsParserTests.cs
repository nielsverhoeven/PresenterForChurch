// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Import;

namespace Pfc.Import.Tests;

public class LyricsParserTests
{
    [Theory]
    [InlineData("Verse 1", SectionKind.Verse, 1)]
    [InlineData("verse", SectionKind.Verse, null)]
    [InlineData("Couplet 2", SectionKind.Verse, 2)]
    [InlineData("Vers 3:", SectionKind.Verse, 3)]
    [InlineData("Chorus", SectionKind.Chorus, null)]
    [InlineData("CHORUS 2", SectionKind.Chorus, 2)]
    [InlineData("Refrein", SectionKind.Chorus, null)]
    [InlineData("[Refrein]", SectionKind.Chorus, null)]
    [InlineData("Refrein (2x)", SectionKind.Chorus, null)]
    [InlineData("Bridge", SectionKind.Bridge, null)]
    [InlineData("Brug 1", SectionKind.Bridge, 1)]
    [InlineData("Pre-Chorus", SectionKind.PreChorus, null)]
    [InlineData("Pre Chorus 2", SectionKind.PreChorus, 2)]
    [InlineData("Prechorus", SectionKind.PreChorus, null)]
    [InlineData("Voorrefrein", SectionKind.PreChorus, null)]
    [InlineData("Ending", SectionKind.Ending, null)]
    [InlineData("Slot", SectionKind.Ending, null)]
    [InlineData("Outro", SectionKind.Ending, null)]
    [InlineData("Intro", SectionKind.Intro, null)]
    [InlineData("Tag", SectionKind.Other, null)]
    public void RecognisesLabels(string line, SectionKind kind, int? number)
    {
        Assert.True(LyricsParser.TryParseLabel(line, out SectionKind k, out int? n, out string? custom));
        Assert.Equal(kind, k);
        Assert.Equal(number, n);
        Assert.Equal(kind == SectionKind.Other ? "Tag" : null, custom);
    }

    [Theory]
    [InlineData("Verse of the day we sing")]
    [InlineData("The chorus of angels")]
    [InlineData("Bridge over troubled")]
    [InlineData("Tagline")]
    [InlineData("")]
    [InlineData("Vers 123")]
    public void IgnoresLyricLines(string line) => Assert.False(LyricsParser.TryParseLabel(line, out _, out _, out _));

    [Fact]
    public void UnlabelledBlocksBecomeVersesInOrder()
    {
        ParsedLyrics p = LyricsParser.Parse("a1\na2\n\nb1\nb2\n\nc1");
        Assert.Equal(["V1", "V2", "V3"], p.Sections.Select(s => s.Label));
        Assert.Equal(["a1", "a2"], p.Sections[0].Lines);
        Assert.Equal(3, p.UnlabelledBlocks);
        Assert.Equal(0, p.LabelledBlocks);
        Assert.False(p.HasCustomOrder);
    }

    [Fact]
    public void LabelsApplyToTheFollowingBlock()
    {
        ParsedLyrics p = LyricsParser.Parse("Verse 1\nv1a\nv1b\n\nRefrein\nr1\nr2\n\nCouplet 2\nv2a\n\nBrug\nbr\n\nSlot\nend");
        Assert.Equal(["V1", "R", "V2", "B", "E"], p.Sections.Select(s => s.Label));
        Assert.Equal(["v1a", "v1b"], p.Sections[0].Lines);
        Assert.Equal(5, p.LabelledBlocks);
    }

    [Fact]
    public void LabelWithBlankLineBeforeTextAndLabelWithoutPrecedingBlankLine()
    {
        ParsedLyrics p = LyricsParser.Parse("Chorus\n\nc1\nc2\nVerse 2\nv2");
        Assert.Equal(["R", "V2"], p.Sections.Select(s => s.Label));
        Assert.Equal(["c1", "c2"], p.Sections[0].Lines);
    }

    [Fact]
    public void RepeatedChorusIsMergedIntoAnArrangement()
    {
        ParsedLyrics p = LyricsParser.Parse("Verse 1\nv1\n\nChorus\nc\n\nVerse 2\nv2\n\nChorus\nc\n\nBridge\nb\n\nChorus\nc");
        Assert.Equal(["V1", "R", "V2", "B"], p.Sections.Select(s => s.Label));
        Assert.Equal(["V1", "R", "V2", "R", "B", "R"], p.Order);
        Assert.Equal(2, p.RepeatsMerged);
        Assert.True(p.HasCustomOrder);
    }

    [Fact]
    public void UnlabelledRepeatOfAnEarlierBlockIsAlsoMerged()
    {
        ParsedLyrics p = LyricsParser.Parse("a\n\nb\n\nb\n\nc");
        Assert.Equal(["V1", "V2", "V3"], p.Sections.Select(s => s.Label));
        Assert.Equal(["V1", "V2", "V2", "V3"], p.Order);
    }

    [Fact]
    public void SameLabelWithDifferentTextGetsTheNextNumber()
    {
        ParsedLyrics p = LyricsParser.Parse("Chorus\nfirst\n\nChorus\nsecond\n\nVerse 1\nx\n\nVerse 1\ny");
        Assert.Equal(["R", "R2", "V1", "V2"], p.Sections.Select(s => s.Label));
    }

    /// <summary>A blank line inside a labelled verse or chorus is where a slide ended, not where the section ends.</summary>
    [Fact]
    public void BlocksAfterALabelStayInThatSectionWhenVersesAreLabelled()
    {
        ParsedLyrics p = LyricsParser.Parse("Verse 1\na1\na2\n\na3\na4\n\nChorus\nc1\n\nc2\n\nVerse 2\nb1\n\nChorus\nc1\n\nc2");
        Assert.Equal(["V1", "R", "V2"], p.Sections.Select(s => s.Label));
        Assert.Equal(["a1", "a2", "a3", "a4"], p.Sections[0].Lines);
        Assert.Equal(["c1", "c2"], p.Sections[1].Lines);
        Assert.Equal(["V1", "R", "V2", "R"], p.Order);
        Assert.Equal(0, p.UnlabelledBlocks);
    }

    /// <summary>When only the chorus is named, the other blocks are the verses.</summary>
    [Fact]
    public void BlocksWithoutALabelAreVersesWhenNoVerseIsLabelled()
    {
        ParsedLyrics p = LyricsParser.Parse("one\n\nChorus\nc\n\ntwo\n\nChorus\nc\n\nthree");
        Assert.Equal(["V1", "R", "V2", "V3"], p.Sections.Select(s => s.Label));
        Assert.Equal(["V1", "R", "V2", "R", "V3"], p.Order);
    }

    [Fact]
    public void AnUnlabelledStartBeforeALabelledVerseIsAVerseOfItsOwn()
    {
        ParsedLyrics p = LyricsParser.Parse("start\n\nVerse 2\ntwo");
        Assert.Equal(["V1", "V2"], p.Sections.Select(s => s.Label));
    }

    [Fact]
    public void TagBecomesAnOtherSectionWithAName()
    {
        ParsedLyrics p = LyricsParser.Parse("Tag\nfinal line");
        Assert.Equal(SectionKind.Other, p.Sections[0].Kind);
        Assert.Equal("Tag", p.Sections[0].Label);
    }

    [Fact]
    public void EmptyAndLabelOnlyInputGiveNoSections()
    {
        Assert.Empty(LyricsParser.Parse(string.Empty).Sections);
        Assert.Empty(LyricsParser.Parse("Chorus").Sections);
    }
}

public class SongbookInferenceTests
{
    [Theory]
    [InlineData("Psalm 42", "Psalm", 42, true)]
    [InlineData("Ps. 150", "Psalm", 150, true)]
    [InlineData("gezang 7", "Gezang", 7, true)]
    [InlineData("Psalm 42 - Some title", "Psalm", 42, true)]
    [InlineData("Opwekking 123", "Opwekking", 123, true)]
    [InlineData("Hallelujah 9", "Hallelujah", 9, false)]
    public void Extracts(string title, string canonical, int number, bool known)
    {
        SongbookCandidate? c = SongbookInference.Extract(title);
        Assert.NotNull(c);
        Assert.Equal((canonical, number, known), (c.Canonical, c.Number, c.Known));
    }

    [Theory]
    [InlineData("Hallelujah 9 and more words")]
    [InlineData("Psalm")]
    [InlineData("42")]
    [InlineData("A 1999 song")]
    [InlineData("Song of the sea")]
    [InlineData("Hallelujah 0")]
    [InlineData("Hallelujah 12345")]
    [InlineData("")]
    public void RejectsOrdinaryTitles(string title) => Assert.Null(SongbookInference.Extract(title));

    /// <summary>Two different tags need different labels, otherwise the order of the song shows the first one twice.</summary>
    [Fact]
    public void DifferentTagsHaveDifferentLabels()
    {
        ParsedLyrics p = LyricsParser.Parse("Verse 1\na\n\nTag\nt1\n\nVerse 2\nb\n\nTag\nt2\n\nTag\nt1");
        Assert.Equal(["V1", "Tag", "V2", "Tag2"], p.Sections.Select(s => s.Label));
        Assert.Equal(["V1", "Tag", "V2", "Tag2", "Tag"], p.Order);
        var song = new Song { Sections = p.Sections, Arrangements = [new Arrangement("O", p.Order)], DefaultArrangement = "O" };
        Assert.Equal(["a", "t1", "b", "t2", "t1"], song.ResolveSections("O").SelectMany(s => s.Lines));
    }
}
