// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Show;
using EngineV1 = Pfc.Engine.V1;

namespace Pfc.Engine.Client.Tests;

public class SceneMapperTests
{
    private static readonly Domain.TextStyle Main = new("Inter", 108, "#FFFFFF", true, true, TextAlignment.Left,
        new TextShadow(2, 4, 8, "#80102030"), new TextOutline(5.4, "#112233"));

    private static SceneModel Model(
        bool blank = false,
        BackgroundScene? background = null,
        SlideScene? slide = null,
        LowerThirdScene? lowerThird = null,
        AnnouncementScene? announcement = null,
        OverlayScene? overlay = null,
        MessageScene? message = null,
        StageScene? stage = null) =>
        new(7, blank, background ?? new BackgroundScene("#000000", null), slide, lowerThird, announcement, overlay, message,
            stage ?? new StageScene(null, null, string.Empty, null, string.Empty, null, true));

    private static SlideScene Slide(string? imagePath = null, string text = "Line one\nLine two", string? footer = "Footer line", VerticalAlignment v = VerticalAlignment.Middle) =>
        new("V1", text, Main, v, new Margins(96, 72, 144, 140), footer, new Domain.TextStyle("Inter", 27, "#B3FFFFFF", false, false, TextAlignment.Center, null, null), imagePath);

    [Fact]
    public void Blank_flag_and_background_colour_and_image()
    {
        EngineV1.Scene s = SceneMapper.Map(Model(blank: true, background: new BackgroundScene("#2040C0", "/img/bg.jpg")));
        Assert.True(s.Blank);
        Assert.Equal((32u, 64u, 192u, false), (s.Background.Color.R, s.Background.Color.G, s.Background.Color.B, s.Background.Color.HasA));
        Assert.Equal("/img/bg.jpg", s.Background.ImagePath);
        Assert.Equal(EngineV1.ImageFit.Cover, s.Background.Fit);

        EngineV1.Scene plain = SceneMapper.Map(Model());
        Assert.False(plain.Blank);
        Assert.Equal(string.Empty, plain.Background.ImagePath);
        Assert.Null(plain.Slide);
        Assert.Null(plain.LowerThird);
        Assert.Null(plain.Announcement);
        Assert.Null(plain.Overlay);
        Assert.Null(plain.Message);
        Assert.NotNull(plain.Stage);
    }

    [Fact]
    public void Slide_text_style_and_footer()
    {
        EngineV1.TextSlide t = SceneMapper.Map(Model(slide: Slide())).Slide;
        Assert.Equal("Line one\nLine two", t.Text);
        Assert.Equal("Footer line", t.Footer);
        Assert.Equal("V1", t.Label);

        EngineV1.TextStyle st = t.Style;
        Assert.Equal("Inter", st.FontFamily);
        Assert.Equal(108f / 1080f, st.Size, 5);
        Assert.Equal((255u, 255u, 255u, false), (st.Color.R, st.Color.G, st.Color.B, st.Color.HasA));
        Assert.True(st.Bold);
        Assert.True(st.Italic);
        Assert.Equal(EngineV1.HAlign.HLeft, st.Halign);
        Assert.Equal(EngineV1.VAlign.VMiddle, st.Valign);
        Assert.Equal((96f + 144f) / 2 / 1920f, st.MarginX, 5);
        Assert.Equal((72f + 140f) / 2 / 1080f, st.MarginY, 5);
        Assert.True(st.AutoShrink);
        Assert.Equal(4f / 1080f, st.Shadow.Offset, 5);
        Assert.Equal(8f / 1080f, st.Shadow.Blur, 5);
        Assert.Equal((16u, 32u, 48u, 128u), (st.Shadow.Color.R, st.Shadow.Color.G, st.Shadow.Color.B, st.Shadow.Color.A));
        Assert.Equal(5.4f / 1080f, st.OutlineWidth, 5);
        Assert.Equal((17u, 34u, 51u), (st.OutlineColor.R, st.OutlineColor.G, st.OutlineColor.B));

        EngineV1.TextStyle f = t.FooterStyle;
        Assert.Equal(27f / 1080f, f.Size, 5);
        Assert.Equal(EngineV1.VAlign.VBottom, f.Valign);
        Assert.Equal(EngineV1.HAlign.HCenter, f.Halign);
        Assert.Equal(179u, f.Color.A);
        Assert.Null(f.Shadow);
        Assert.Equal(0f, f.OutlineWidth);
    }

    [Theory]
    [InlineData(VerticalAlignment.Top, EngineV1.VAlign.VTop, 72f)]
    [InlineData(VerticalAlignment.Middle, EngineV1.VAlign.VMiddle, 106f)]
    [InlineData(VerticalAlignment.Bottom, EngineV1.VAlign.VBottom, 140f)]
    public void Vertical_alignment_picks_the_matching_margin(VerticalAlignment v, EngineV1.VAlign expected, float marginPx)
    {
        EngineV1.TextStyle st = SceneMapper.Map(Model(slide: Slide(v: v))).Slide.Style;
        Assert.Equal(expected, st.Valign);
        Assert.Equal(marginPx / 1080f, st.MarginY, 5);
    }

    [Fact]
    public void Missing_footer_is_empty_and_text_slides_have_no_image()
    {
        EngineV1.Scene s = SceneMapper.Map(Model(slide: Slide(footer: null)));
        Assert.Equal(string.Empty, s.Slide.Footer);
        Assert.Equal(string.Empty, s.Background.ImagePath);
    }

    [Fact]
    public void Image_slide_becomes_a_contained_background_image_without_text()
    {
        EngineV1.Scene s = SceneMapper.Map(Model(background: new BackgroundScene("#101010", "/theme/bg.png"), slide: Slide("/pics/welcome.png", text: "", footer: null)));
        Assert.Null(s.Slide);
        Assert.Equal("/pics/welcome.png", s.Background.ImagePath);
        Assert.Equal(EngineV1.ImageFit.Contain, s.Background.Fit);
        Assert.Equal(16u, s.Background.Color.R);
    }

    [Fact]
    public void Lower_third()
    {
        var lt = new LowerThirdScene("A Title", "A subtitle", Main with { FontSize = 64.8, Shadow = null, Outline = null, Alignment = TextAlignment.Center }, Main);
        EngineV1.LowerThird m = SceneMapper.Map(Model(lowerThird: lt)).LowerThird;
        Assert.Equal(("A Title", "A subtitle"), (m.Title, m.Subtitle));
        Assert.Equal(64.8f / 1080f, m.Style.Size, 5);
        Assert.Equal(EngineV1.VAlign.VBottom, m.Style.Valign);
        Assert.Equal(EngineV1.HAlign.HLeft, m.Style.Halign);
        Assert.Equal(96f / 1920f, m.Style.MarginX, 5);
        Assert.Equal(90f / 1080f, m.Style.MarginY, 5);
        Assert.Null(m.BandColor);

        EngineV1.LowerThird noSub = SceneMapper.Map(Model(lowerThird: lt with { Subtitle = null })).LowerThird;
        Assert.Equal(string.Empty, noSub.Subtitle);
    }

    [Fact]
    public void Announcement_image_and_text()
    {
        EngineV1.Announcement a = SceneMapper.Map(Model(announcement: new AnnouncementScene("/pics/a.png", "Text", Main))).Announcement;
        Assert.Equal(("/pics/a.png", "Text"), (a.ImagePath, a.Text));
        Assert.Equal(EngineV1.VAlign.VMiddle, a.Style.Valign);
        Assert.Equal(0.05f, a.Style.MarginX, 5);

        EngineV1.Announcement textOnly = SceneMapper.Map(Model(announcement: new AnnouncementScene(null, "Only text", Main))).Announcement;
        Assert.Equal((string.Empty, "Only text"), (textOnly.ImagePath, textOnly.Text));
    }

    [Fact]
    public void Overlay_logo()
    {
        EngineV1.Overlay o = SceneMapper.Map(Model(overlay: new OverlayScene(true, "/logo.png"))).Overlay;
        Assert.True(o.LogoVisible);
        Assert.Equal("/logo.png", o.LogoPath);
        Assert.Equal(string.Empty, SceneMapper.Map(Model(overlay: new OverlayScene(true, null))).Overlay.LogoPath);
    }

    [Fact]
    public void Message_is_drawn_at_the_top()
    {
        EngineV1.Message m = SceneMapper.Map(Model(message: new MessageScene("Please silence phones", Main with { FontSize = 75.6 }))).Message;
        Assert.Equal("Please silence phones", m.Text);
        Assert.Equal(75.6f / 1080f, m.Style.Size, 5);
        Assert.Equal(EngineV1.VAlign.VTop, m.Style.Valign);
    }

    [Fact]
    public void Stage_content()
    {
        EngineV1.StageContent s = SceneMapper.Map(Model(stage: new StageScene("Item title", "V1", "Current text", "V2", "Next text", "Wrap up", true))).Stage;
        Assert.Equal(("Current text", "Next text", "Item title", "Wrap up", true), (s.CurrentText, s.NextText, s.ItemTitle, s.StageMessage, s.ShowClock));
        Assert.Equal(0u, s.Layout);
        Assert.Equal(0, s.TimerEndUnixMs);

        EngineV1.StageContent empty = SceneMapper.Map(Model(stage: new StageScene(null, null, string.Empty, null, string.Empty, null, false))).Stage;
        Assert.Equal((string.Empty, string.Empty, false), (empty.ItemTitle, empty.StageMessage, empty.ShowClock));
    }

    [Theory]
    [InlineData("#FF8000", 255u, 128u, 0u, false, 0u)]
    [InlineData("#80FF8000", 255u, 128u, 0u, true, 128u)]
    [InlineData("#FFFF8000", 255u, 128u, 0u, false, 0u)]
    [InlineData("not a colour", 1u, 2u, 3u, false, 0u)]
    [InlineData("#12345", 1u, 2u, 3u, false, 0u)]
    [InlineData("", 1u, 2u, 3u, false, 0u)]
    public void Colours(string text, uint r, uint g, uint b, bool hasAlpha, uint alpha)
    {
        EngineV1.Color c = SceneMapper.ParseColor(text, 1, 2, 3);
        Assert.Equal((r, g, b, hasAlpha), (c.R, c.G, c.B, c.HasA));
        if (hasAlpha)
        {
            Assert.Equal(alpha, c.A);
        }
    }

    [Fact]
    public void Equal_models_give_equal_scenes_and_sequence_numbers_do_not_matter()
    {
        SceneModel a = Model(slide: Slide());
        SceneModel b = a with { Seq = 99 };
        Assert.Equal(SceneMapper.Map(a), SceneMapper.Map(b));
        Assert.NotEqual(SceneMapper.Map(a), SceneMapper.Map(a with { Blank = true }));
    }

    [Fact]
    public void Blocks_replace_the_text_and_use_fractions_of_the_output()
    {
        Assert.False(SceneMapper.Map(Model(slide: Slide())).Slide.UseBlocks);

        var text = new ThemeBlock
        {
            Content = ThemeBlockContent.Text, X = 192, Y = 108, Width = 960, Height = 540, Style = Main, VerticalAlignment = VerticalAlignment.Bottom,
            LineSpacing = 1.5, ShrinkToFit = false, Padding = 54, FillColor = "#80112233", BorderWidth = 10.8, BorderColor = "#445566", CornerRadius = 21.6, Opacity = 0.75,
        };
        var picture = new ThemeBlock { Content = ThemeBlockContent.Picture, Width = 192, Height = 108, ImagePath = "/img/a.png", PictureFit = PictureFit.Cover, AudienceOnly = true };
        EngineV1.TextSlide slide = SceneMapper.Map(Model(slide: Slide() with { Blocks = [new SlideBlock(picture, null), new SlideBlock(text, "words")] })).Slide;
        Assert.True(slide.UseBlocks);
        Assert.Equal(2, slide.Blocks.Count);
        Assert.Equal(("/img/a.png", EngineV1.ImageFit.Cover, true), (slide.Blocks[0].ImagePath, slide.Blocks[0].ImageFit, slide.Blocks[0].AudienceOnly));
        Assert.Null(slide.Blocks[0].Style);

        EngineV1.Block b = slide.Blocks[1];
        Assert.Equal((0.1f, 0.1f, 0.5f, 0.5f), (b.X, b.Y, b.Width, b.Height));
        Assert.Equal(("words", 0.25f, 0.01f, 0.02f), (b.Text, b.Transparency, b.BorderWidth, b.CornerRadius));
        Assert.Equal((0x11u, 0x80u), (b.Fill.R, b.Fill.A));
        Assert.Equal((1.5f, false, 0.05f), (b.Style.LineSpacing, b.Style.AutoShrink, b.Style.MarginY));

        // A theme with blocks and nothing to show is still a theme with blocks.
        Assert.True(SceneMapper.Map(Model(slide: Slide() with { Blocks = [] })).Slide.UseBlocks);
    }

    [Fact]
    public void The_stream_gets_its_own_slide_only_when_it_shows_other_lines()
    {
        Assert.Null(SceneMapper.Map(Model(slide: Slide())).StreamSlide);
        EngineV1.Scene s = SceneMapper.Map(Model(slide: Slide()) with { StreamSlide = Slide(text: "Line one") });
        Assert.Equal(("Line one\nLine two", "Line one"), (s.Slide.Text, s.StreamSlide.Text));
        Assert.Equal(s.Slide.Style, s.StreamSlide.Style);
        Assert.Equal(s.Slide.Footer, s.StreamSlide.Footer);
    }
}
