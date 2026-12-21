// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;

namespace Pfc.Domain.Tests;

public class SlideGeneratorTests
{
    private static Theme Theme(int max = 4, bool footer = true) => Pfc.Domain.Theme.Default with { MaxLinesPerSlide = max, FooterEnabled = footer };

    [Fact]
    public void DefaultArrangementIsSectionsInOrder()
    {
        var slides = SlideGenerator.ForSong(TestData.SampleSong(), null, Theme());
        Assert.Equal(["V1", "R", "V2"], slides.Select(s => s.Label));
        Assert.Equal("chorus line a\nchorus line b", slides[1].Text);
        Assert.Equal(SectionKind.Chorus, slides[1].Section);
    }

    [Fact]
    public void LongSectionsSplitEvenlyWithLetterSuffix()
    {
        var slides = SlideGenerator.ForSong(TestData.SampleSong(verseLines: 6), null, Theme(max: 4));
        Assert.Equal(["V1", "V1b", "R", "V2"], slides.Select(s => s.Label));
        Assert.Equal(3, slides[0].Text.Split('\n').Length);
        Assert.Equal(3, slides[1].Text.Split('\n').Length);
        Assert.Equal(1, slides[1].SectionNumber);
    }

    [Fact]
    public void ThreeChunks()
    {
        var song = TestData.SampleSong(verseLines: 9);
        var slides = SlideGenerator.ForSong(song, null, Theme(max: 4));
        Assert.Equal(["V1", "V1b", "V1c"], slides.Take(3).Select(s => s.Label));
    }

    [Fact]
    public void UnlimitedLinesDoNotSplit()
    {
        var slides = SlideGenerator.ForSong(TestData.SampleSong(verseLines: 12), null, Theme(max: 0));
        Assert.Equal(3, slides.Count);
    }

    [Fact]
    public void ArrangementRepeatsAndOrdersSections()
    {
        var song = TestData.SampleSong() with { Arrangements = [new Arrangement("Live", ["V1", "R", "V2", "R", "Missing"])] };
        var slides = SlideGenerator.ForSong(song, "Live", Theme());
        Assert.Equal(["V1", "R", "V2", "R"], slides.Select(s => s.Label));
    }

    [Fact]
    public void DefaultArrangementPropertyIsUsedWhenItemHasNone()
    {
        var song = TestData.SampleSong() with
        {
            Arrangements = [new Arrangement("Orig", ["V1", "R", "V2", "R"])],
            DefaultArrangement = "Orig",
        };
        Assert.Equal(4, SlideGenerator.ForSong(song, null, Theme()).Count);
    }

    [Fact]
    public void UnknownArrangementFallsBackToSectionsInOrder()
    {
        var slides = SlideGenerator.ForSong(TestData.SampleSong(), "nope", Theme());
        Assert.Equal(3, slides.Count);
    }

    [Fact]
    public void FooterHasTitleAuthorsCopyrightAndCcli()
    {
        var slides = SlideGenerator.ForSong(TestData.SampleSong(), null, Theme(), new SlideOptions("98765"));
        Assert.Equal("Placeholder Hymn | A. Writer, B. Composer | © 2001 Example Publishing | CCLI song # 123456 / licence # 98765", slides[0].Footer);
    }

    [Fact]
    public void FooterWithoutLicenceNumber()
    {
        string? footer = SlideGenerator.SongFooter(TestData.SampleSong());
        Assert.EndsWith("CCLI song # 123456", footer);
        Assert.DoesNotContain("licence", footer);
    }

    [Fact]
    public void FooterOmittedWhenThemeHidesIt()
    {
        var slides = SlideGenerator.ForSong(TestData.SampleSong(), null, Theme(footer: false));
        Assert.All(slides, s => Assert.Null(s.Footer));
    }

    [Fact]
    public void CopyrightSymbolNotDoubled()
    {
        string? footer = SlideGenerator.SongFooter(TestData.SampleSong() with { Copyright = "© 1999 X" });
        Assert.Contains("© 1999 X", footer);
        Assert.DoesNotContain("© ©", footer);
    }

    [Fact]
    public void EmptySectionsAreSkipped()
    {
        var song = TestData.SampleSong() with { Sections = [TestData.Section(SectionKind.Verse, 1, "  ", ""), TestData.Section(SectionKind.Chorus, 1, "x")] };
        Assert.Single(SlideGenerator.ForSong(song, null, Theme()));
    }

    private static BiblePassage Passage(int verses, int textLength = 40)
    {
        var bible = new Bible("TST", "Test Translation", "en", null);
        var vs = Enumerable.Range(1, verses).Select(v => new BibleVerse(43, 3, 15 + v, new string('x', textLength))).ToArray();
        return new BiblePassage(bible, new BibleReference(43, 3, 16, 3, 15 + verses), vs);
    }

    [Fact]
    public void PassageSplitsOnVerseBoundaries()
    {
        // each verse ≈ 1 line (40+4 chars at 44/line → 1 line); max 2 lines → 2 verses per slide
        var slides = SlideGenerator.ForPassage(Passage(5), Theme(max: 2));
        Assert.Equal(["John 3:16–17", "John 3:18–19", "John 3:20"], slides.Select(s => s.Label));
        Assert.StartsWith("16 x", slides[0].Text);
        Assert.Equal("John 3:16–17 (Test Translation)", slides[0].Footer);
    }

    [Fact]
    public void PassageUsesDutchBookNamesForDutchTranslations()
    {
        var p = Passage(1) with { Bible = new Bible("NBV", "Nieuwe Bijbelvertaling", "nl", null) };
        var slides = SlideGenerator.ForPassage(p, Theme());
        Assert.Equal("Johannes 3:16", slides[0].Label);
        Assert.Equal("Johannes 3:16 (Nieuwe Bijbelvertaling)", slides[0].Footer);
    }

    [Fact]
    public void LongVerseStaysWholeOnItsOwnSlide()
    {
        var slides = SlideGenerator.ForPassage(Passage(2, textLength: 400), Theme(max: 3));
        Assert.Equal(2, slides.Count);
    }

    [Fact]
    public void PassageAcrossChapterBoundaryLabel()
    {
        var bible = new Bible("T", "T", "en", null);
        var p = new BiblePassage(bible, BibleReference.Parse("Gen 1:31-2:1"),
            [new BibleVerse(1, 1, 31, "a"), new BibleVerse(1, 2, 1, "b")]);
        Assert.Equal("Genesis 1:31–2:1", SlideGenerator.ForPassage(p, Theme(max: 10))[0].Label);
    }

    [Fact]
    public void PassageFooterHiddenByTheme()
    {
        Assert.Null(SlideGenerator.ForPassage(Passage(1), Theme(footer: false))[0].Footer);
    }

    [Fact]
    public void TextSlidesOnePerEntry()
    {
        var slides = SlideGenerator.ForTextSlides(new TextSlidesItem("Welcome", ["Hello\r\nworld", "Second"]));
        Assert.Equal(2, slides.Count);
        Assert.Equal("Hello\nworld", slides[0].Text);
        Assert.Equal("2", slides[1].Label);
    }

    [Fact]
    public void ImageSlideCarriesPath()
    {
        var s = SlideGenerator.ForImage(new ImageItem("/media/logo.png"))[0];
        Assert.Equal("/media/logo.png", s.ImagePath);
        Assert.Equal("logo", s.Label);
    }
}
