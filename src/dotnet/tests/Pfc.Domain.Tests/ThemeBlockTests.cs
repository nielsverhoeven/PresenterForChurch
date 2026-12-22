// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;

namespace Pfc.Domain.Tests;

public class ThemeBlockTests
{
    private static Theme Template(string key) => ThemeTemplates.All.Single(t => t.Key == key).Theme;

    private static Slide TextSlide(string text) => SlideGenerator.ForTextSlides(new TextSlidesItem("Item", [text]))[0];

    private static string[] Shown(Theme theme, Slide slide) => [.. ThemeLayout.Resolve(theme, slide).Select(b => b.Block.Content + ":" + b.Text)];

    [Fact]
    public void A_theme_without_blocks_gives_its_text_area_and_footer()
    {
        Theme theme = Theme.Default with { Margins = new Margins(100, 50, 200, 80), FooterEnabled = true };
        IReadOnlyList<ThemeBlock> blocks = ThemeLayout.BlocksOf(theme);
        Assert.Equal([ThemeBlockContent.Text, ThemeBlockContent.Footer], blocks.Select(b => b.Content));
        Assert.Equal((100d, 50d, 1620d, 950d), (blocks[0].X, blocks[0].Y, blocks[0].Width, blocks[0].Height));
        Assert.Equal(theme.Text, blocks[0].Style);
        Assert.Single(ThemeLayout.BlocksOf(theme with { FooterEnabled = false }));
        Assert.Null(theme.Blocks);
    }

    [Fact]
    public void The_older_properties_follow_the_blocks()
    {
        TextStyle style = Theme.Default.Text with { FontSize = 50, Color = "#112233" };
        var text = new ThemeBlock { Content = ThemeBlockContent.Text, X = 200, Y = 100, Width = 1000, Height = 500, Style = style, VerticalAlignment = VerticalAlignment.Top };
        Theme theme = ThemeLayout.WithBlocks(Theme.Default, [text]);
        Assert.Equal(style, theme.Text);
        Assert.Equal(VerticalAlignment.Top, theme.VerticalAlignment);
        Assert.Equal(new Margins(200, 100, 720, 480), theme.Margins);
        Assert.False(theme.FooterEnabled);
        Assert.InRange(theme.ApproxCharsPerLine, 30, 45);

        // A block far outside the slide never gives margins that leave no room.
        Theme outside = ThemeLayout.WithBlocks(Theme.Default, [text with { X = 1900, Y = -400 }]);
        Assert.True(outside.Margins.Left + outside.Margins.Right < 1920);
        Assert.Equal(0, outside.Margins.Top);
    }

    [Fact]
    public void Every_template_can_be_drawn_and_only_offers_what_its_kind_has()
    {
        Assert.Equal(ThemeTemplates.All.Count, ThemeTemplates.All.Select(t => t.Key).Distinct().Count());
        foreach (ThemeKind kind in Enum.GetValues<ThemeKind>())
        {
            Assert.NotEmpty(ThemeTemplates.For(kind));
        }

        foreach (ThemeTemplate t in ThemeTemplates.All)
        {
            Assert.Equal(t.Kind, t.Theme.Kind);
            Assert.True(ThemeLayout.AreValid(t.Theme.Blocks) && ThemeLayout.AreValid(t.Theme.TitleBlocks), t.Key);
            Assert.Contains(t.Theme.Blocks!, b => b.Content == ThemeBlockContent.Text);
            Assert.All(ThemeLayout.AllBlocks(t.Theme), b => Assert.Contains(b.Content, ThemeLayout.ContentsFor(t.Kind)));
            Assert.All(ThemeLayout.AllBlocks(t.Theme), b => Assert.True(b.X >= 0 && b.Y >= 0 && b.X + b.Width <= 1920 && b.Y + b.Height <= 1080, t.Key + " " + b.Id));
            Assert.Equal(t.Theme.Blocks!.Count, t.Theme.Blocks.Select(b => b.Id).Distinct().Count());
        }
    }

    [Fact]
    public void A_new_block_of_every_content_is_valid_and_has_an_id_of_its_own()
    {
        ThemeBlock[] blocks = [.. Enum.GetValues<ThemeBlockContent>().Select(c => ThemeTemplates.NewBlock(c))];
        Assert.True(ThemeLayout.AreValid(blocks));
        Assert.Equal(blocks.Length, blocks.Select(b => b.Id).Distinct().Count());
    }

    [Fact]
    public void A_song_fills_title_authors_and_copyright()
    {
        Slide slide = SlideGenerator.ForSong(TestData.SampleSong(), null, Template("SongTitled"))[0];
        Assert.Equal(
            ["Title:Placeholder Hymn", "Shape:", "Text:" + slide.Text, "Authors:A. Writer, B. Composer", "Copyright:© 2001 Example Publishing | CCLI song # 123456"],
            Shown(Template("SongTitled"), slide));
        Assert.Equal((1, 3), (slide.Fields!.Number, slide.Fields.Count));
    }

    [Fact]
    public void A_bible_text_fills_reference_and_translation_and_follows_the_verse_options()
    {
        var bible = new Bible("T", "Test Translation", "en", null);
        var passage = new BiblePassage(bible, BibleReference.Parse("John 3:1-2"), [new BibleVerse(43, 3, 1, "First words."), new BibleVerse(43, 3, 2, "Second words.")]);
        Theme theme = Template("BibleReferenceBelow");
        Slide slide = Assert.Single(SlideGenerator.ForPassage(passage, theme));
        Assert.Equal(["Text:1 First words.\n2 Second words.", "Reference:" + slide.Label, "Translation:Test Translation"], Shown(theme, slide));

        Slide plain = Assert.Single(SlideGenerator.ForPassage(passage, theme with { HideVerseNumbers = true, RunOnVerses = true }));
        Assert.Equal("First words. Second words.", plain.Text);
    }

    [Fact]
    public void A_presentation_slide_has_a_title_a_subtitle_and_text()
    {
        Theme theme = Template("PresentationTitleText");
        Slide slide = TextSlide("# The title\n## The subtitle\nline one\nline two");
        Assert.Equal("The title\nThe subtitle\nline one\nline two", slide.Text);
        Assert.Equal(["Title:The title", "Shape:", "Subtitle:The subtitle", "Text:line one\nline two", "SlideNumber:1 / 1"], Shown(theme, slide));
        Assert.False(ThemeLayout.UsesTitleLayout(theme, slide));

        Slide title = TextSlide("# Only a title");
        Assert.True(ThemeLayout.UsesTitleLayout(theme, title));
        Assert.Equal(["Title:Only a title", "Shape:"], Shown(theme, title));

        // Not a title: a hash without a space, or not on the first line.
        Assert.Equal("#1 in the list", TextSlide("#1 in the list").Text);
        Assert.Equal("text\n# not a title", TextSlide("text\n# not a title").Text);
    }

    [Fact]
    public void A_title_without_a_block_of_its_own_stays_in_the_text()
    {
        Slide slide = TextSlide("# The title\n## The subtitle\nbody");
        Assert.Equal("The title\nThe subtitle\nbody", ThemeLayout.Resolve(Theme.Default, slide)[0].Text);
        Theme hidden = Template("PresentationTitleText") with { };
        hidden = hidden with { Blocks = [.. hidden.Blocks!.Select(b => b.Content == ThemeBlockContent.Title ? b with { Hidden = true } : b)] };
        Assert.Contains("Text:The title\nbody", Shown(hidden, slide));
    }

    [Fact]
    public void Hidden_and_empty_blocks_are_left_out_and_capitals_are_applied()
    {
        TextStyle style = Theme.Default.Text;
        Theme theme = ThemeLayout.WithBlocks(Theme.Default,
        [
            new ThemeBlock { Content = ThemeBlockContent.Shape, Width = 100, Height = 100, Hidden = true },
            new ThemeBlock { Content = ThemeBlockContent.Reference, Width = 100, Height = 100, Style = style, FillColor = "#FF0000" },
            new ThemeBlock { Content = ThemeBlockContent.Text, Width = 100, Height = 100, Style = style, Uppercase = true },
        ]);
        Assert.Equal(["Text:SOME WORDS"], Shown(theme, TextSlide("some words")));
    }

    [Fact]
    public void Blocks_from_outside_are_checked()
    {
        ThemeBlock good = ThemeTemplates.NewBlock(ThemeBlockContent.Text);
        Assert.True(ThemeLayout.AreValid(null) && ThemeLayout.AreValid([good]));
        Assert.False(ThemeLayout.AreValid([null!]));
        Assert.False(ThemeLayout.AreValid([good with { Style = null }]));
        Assert.False(ThemeLayout.AreValid([good with { Width = 0 }]));
        Assert.False(ThemeLayout.AreValid([good with { X = double.NaN }]));
        Assert.False(ThemeLayout.AreValid([good with { Content = (ThemeBlockContent)99 }]));
        Assert.False(ThemeLayout.AreValid([.. Enumerable.Repeat(good, ThemeLayout.MaxBlocks + 1)]));
    }

    [Fact]
    public void A_kind_default_is_used_for_items_without_a_theme()
    {
        Theme songs = Theme.Default with { Id = 5, Name = "Songs" };
        Theme own = Theme.Default with { Id = 6, Name = "Own" };
        var content = new InMemoryServiceContent();
        content.Add(TestData.SampleSong());
        content.Add(songs);
        content.Add(own);
        content.DefaultThemeIds[ServiceItemKind.Song] = 5;
        var service = new Service { Name = "S", Items = [new SongItem(7), new SongItem(7) { ThemeId = 6 }, new TextSlidesItem("T", ["x"])] };
        CompiledService compiled = ServiceCompiler.Compile(service, content);
        Assert.Equal([5L, 6L, null], compiled.Items.Select(i => i.ThemeId));
    }
}
