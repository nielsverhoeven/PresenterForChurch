// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Show;
using static Pfc.Show.Tests.Helpers;

namespace Pfc.Show.Tests;

public class SceneBuilderTests
{
    private static readonly Theme Dark = Theme.Default;
    private static readonly Theme Blue = Theme.Default with { Id = 4, BackgroundColor = "#001133", BackgroundImagePath = "/bg.jpg" };

    private static Theme Resolve(long? id) => id == 4 ? Blue : Dark;

    [Fact]
    public void EmptyStateGivesBackgroundOnly()
    {
        using var c = Loaded();
        SceneModel s = SceneBuilder.Build(c.State, Resolve);
        Assert.Null(s.Slide);
        Assert.Null(s.LowerThird);
        Assert.Null(s.Overlay);
        Assert.False(s.Blank);
        Assert.Equal("#000000", s.Background.Color);
        Assert.Equal("A text 1", s.Stage.NextText);
    }

    [Fact]
    public void LiveSlideCarriesTextStyleAndFooter()
    {
        var svc = Service(1, new CompiledServiceItem("S", ServiceItemKind.Song, "Hymn", 4,
            [new Slide("V1", "line 1\nline 2", "Hymn | © X", null, SectionKind.Verse, 1), new Slide("R", "chorus")]));
        using var c = Loaded(svc);
        c.Do(new SlideNext());
        SceneModel s = SceneBuilder.Build(c.State, Resolve);
        Assert.Equal("line 1\nline 2", s.Slide!.Text);
        Assert.Equal("V1", s.Slide.Label);
        Assert.Equal("Hymn | © X", s.Slide.Footer);
        Assert.Same(Blue.Text, s.Slide.Style);
        Assert.Equal("#001133", s.Background.Color);
        Assert.Equal("/bg.jpg", s.Background.ImagePath);
        Assert.Equal("chorus", s.Stage.NextText);
        Assert.Equal("Hymn", s.Stage.ItemTitle);
        Assert.Equal(c.State.Seq, s.Seq);
    }

    [Fact]
    public void BlankLogoAndLayers()
    {
        using var c = Loaded();
        c.Do(new SlideNext());
        c.Do(new OutputBlank(true));
        c.Do(new OutputLogo(true));
        c.Do(new LowerThirdShow("Jane", "Reader"));
        c.Do(new MessageShow("Hi"));
        c.Do(new AnnouncementShow("/a.png"));
        c.Do(new StageMessage("Time!"));
        SceneModel s = SceneBuilder.Build(c.State, Resolve, new SceneOptions(LogoPath: "/logo.png"));
        Assert.True(s.Blank);
        Assert.NotNull(s.Slide);
        Assert.Equal(new OverlayScene(true, "/logo.png"), s.Overlay);
        Assert.Equal("Jane", s.LowerThird!.Title);
        Assert.True(s.LowerThird.TitleStyle.FontSize < Dark.Text.FontSize);
        Assert.Equal("Hi", s.Message!.Text);
        Assert.Equal("/a.png", s.Announcement!.ImagePath);
        Assert.Equal("Time!", s.Stage.Message);
        Assert.True(s.Stage.ShowClock);
    }

    [Fact]
    public void ImageSlides()
    {
        var svc = Service(1, new CompiledServiceItem("I", ServiceItemKind.Image, "Pic", null, [new Slide("pic", "", null, "/p.png")]));
        using var c = Loaded(svc);
        c.Do(new SlideNext());
        Assert.Equal("/p.png", SceneBuilder.Build(c.State, Resolve).Slide!.ImagePath);
    }

    [Fact]
    public void SameStateGivesEqualScene()
    {
        using var c = Loaded();
        c.Do(new SlideNext());
        Assert.Equal(SceneBuilder.Build(c.State, Resolve), SceneBuilder.Build(c.State, Resolve));
    }

    [Theory]
    [InlineData("#1E2329", "#FFFFFF")]
    [InlineData("#FF1E2329", "#FFFFFF")]
    [InlineData("#FFEEAA", "#FFEEAA")]
    public void TextsOverTheSlideStayReadableWithADarkTextOnALightPanel(string text, string expected)
    {
        Theme card = ThemeTemplates.For(ThemeKind.Presentation)[0].Theme;
        card = card with { Text = card.Text with { Color = text } };
        using var c = Loaded();
        c.Do(new SlideNext());
        c.Do(new LowerThirdShow("Jane", "Reader"));
        c.Do(new MessageShow("Hi"));
        c.Do(new AnnouncementShow(null, "Coffee"));
        SceneModel s = SceneBuilder.Build(c.State, _ => card);
        Assert.Equal([expected, expected, expected, expected],
            new[] { s.LowerThird!.TitleStyle, s.LowerThird.SubtitleStyle, s.Message!.Style, s.Announcement!.Style }.Select(t => t.Color));
        Assert.Equal(text, s.Slide!.Style.Color);

        // Themes without blocks look as they did.
        Assert.Equal(text, SceneBuilder.Build(c.State, _ => card with { Blocks = null }).Message!.Style.Color);
    }
}
