// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Contracts;
using Pfc.Central.Editing;
using Pfc.Domain;

namespace Pfc.Central.Tests;

public sealed class LibraryModelTests
{
    private static SongPayload Stored => new()
    {
        Title = "Invented hymn",
        Authors = ["A. Writer", "B. Composer"],
        Copyright = "Invented 2027",
        CcliNumber = "0",
        Songbook = "Test book",
        SongbookNumber = 12,
        Language = "en",
        Sections =
        [
            new SongSection(SectionKind.Verse, 1, ["First line", "", "Third line"]),
            new SongSection(SectionKind.Chorus, 1, ["Chorus line"]),
            new SongSection(SectionKind.Other, 1, ["Spoken"], "Tag"),
        ],
        Arrangements = [new Arrangement("Short", ["V1", "R", "Tag", "R"])],
        DefaultArrangement = "Short",
    };

    [Fact]
    public void A_song_survives_the_form_unchanged()
    {
        SongPayload again = SongEditModel.From(Stored).ToPayload();
        Assert.Equal(CentralJson.ContentHash(ItemKinds.Song, Stored), CentralJson.ContentHash(ItemKinds.Song, again));
        Assert.Empty(SongEditModel.From(Stored).Validate());
    }

    [Fact]
    public void Arrangements_follow_a_section_that_is_renumbered_or_removed()
    {
        SongEditModel model = SongEditModel.From(Stored);
        model.Sections[0].Number = 4;
        model.SetKind(model.Sections[2], SectionKind.Bridge);
        Assert.Equal(["V4", "R", "B", "R"], model.ToPayload().Arrangements[0].SectionLabels);

        model.RemoveSection(model.Sections[1]);
        Assert.Equal(["V4", "B"], model.ToPayload().Arrangements[0].SectionLabels);
    }

    [Fact]
    public void New_sections_get_the_next_number_of_their_kind()
    {
        SongEditModel model = SongEditModel.New();
        Assert.Equal("V2", model.AddSection(SectionKind.Verse).Label);
        Assert.Equal("R", model.AddSection(SectionKind.Chorus).Label);
        Assert.Equal("R2", model.AddSection(SectionKind.Chorus).Label);
    }

    [Fact]
    public void Lines_are_tidied()
    {
        Assert.Equal(["one", "", "two"], SongEditModel.TextLines("\r\n\r\none  \r\n\r\ntwo\r\n\r\n"));
        Assert.Empty(SongEditModel.TextLines(" \n "));
    }

    [Fact]
    public void The_default_arrangement_follows_a_new_name_and_goes_with_its_arrangement()
    {
        SongEditModel model = SongEditModel.From(Stored);
        model.Arrangements[0].Name = "Evening";
        Assert.Equal("Evening", model.ToPayload().DefaultArrangement);
        model.RemoveArrangement(model.Arrangements[0]);
        Assert.Null(model.ToPayload().DefaultArrangement);
    }

    [Fact]
    public void A_song_with_mistakes_is_not_saved()
    {
        SongEditModel model = SongEditModel.From(Stored);
        model.Title = " ";
        model.SongbookNumber = "twelve";
        model.AddSection(SectionKind.Verse).Number = 1;
        model.AddArrangement().Name = "short";
        model.AddArrangement().Sections.Clear();
        IReadOnlyList<string> problems = model.Validate();
        Assert.Contains(problems, p => p.Contains("title", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("whole number", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("label V1", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("More than one arrangement", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("has no sections", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("#abc", "#abc")]
    [InlineData("#A0B1C2", "#A0B1C2")]
    [InlineData("#80FF0000", "rgba(255,0,0,0.502)")]
    [InlineData("red", "#000000")]
    [InlineData("#12345", "#000000")]
    [InlineData("#fff;background:url(x)", "#000000")]
    [InlineData("#fff\n", "#000000")]
    [InlineData(null, "#000000")]
    public void Only_hex_colours_reach_css(string? value, string css) => Assert.Equal(css, CssGuard.Color(value));

    [Theory]
    [InlineData("Inter", true)]
    [InlineData("Source Sans 3", true)]
    [InlineData("x'; background:url(//example.org)", false)]
    [InlineData("a\"b", false)]
    [InlineData("a\\b", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public void Only_plain_font_names_reach_css(string value, bool safe)
    {
        Assert.Equal(safe, CssGuard.IsFontFamily(value));
        Assert.Equal(safe, CssGuard.FontList(value).Contains('\'', StringComparison.Ordinal));
    }

    [Fact]
    public void A_colour_picker_keeps_the_alpha()
    {
        Assert.Equal("#80112233", CssGuard.WithRgb("#80FFFFFF", "#112233"));
        Assert.Equal("#112233", CssGuard.WithRgb("#FFF", "#112233"));
        Assert.Equal("#FFFFFF", CssGuard.Opaque("#80FFFFFF"));
        Assert.Equal("#aabbcc", CssGuard.Opaque("#abc"));
    }

    [Fact]
    public void A_theme_survives_the_form_unchanged_and_bad_values_are_refused()
    {
        var media = Guid.NewGuid();
        ThemePayload stored = ThemePayload.From(Theme.Default with { Name = "Look", Text = Theme.Default.Text with { Outline = new TextOutline(3, "#000000") } }, media);
        ThemeEditModel model = ThemeEditModel.From(stored);
        Assert.Empty(model.Validate());
        Assert.Equal(CentralJson.ContentHash(ItemKinds.Theme, stored), CentralJson.ContentHash(ItemKinds.Theme, model.ToPayload()));

        model.Name = string.Empty;
        model.BackgroundColor = "blue";
        model.Text.FontFamily = "x;y";
        model.MarginLeft = 1900;
        model.MarginRight = 100;
        Assert.Equal(4, model.Validate().Count);
    }

    [Fact]
    public void A_preview_holds_nothing_that_was_typed_freely()
    {
        const string Attack = "x');background:url(//example.org/";
        Theme theme = Theme.Default with { BackgroundColor = Attack, Text = Theme.Default.Text with { FontFamily = Attack, Color = Attack } };
        ThemePayload payload = ThemePayload.From(theme);
        string css = ThemePreviewStyle.Slide(payload, Attack) + ThemePreviewStyle.Text(payload.Theme.Text) + ThemePreviewStyle.Area(payload.Theme);
        Assert.DoesNotContain("example.org", css, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../../etc/passwd", null, "passwd")]
    [InlineData("C:\\folder\\photo.png", null, "photo.png")]
    [InlineData("..", null, "file")]
    [InlineData("a<b>:c.png", null, "abc.png")]
    [InlineData("Holiday", ".jpg", "Holiday.jpg")]
    [InlineData("Holiday.JPG", ".jpg", "Holiday.JPG")]
    public void File_names_have_no_folders(string name, string? extension, string expected) =>
        Assert.Equal(expected, MediaFiles.SafeName(name, extension));

    [Theory]
    [InlineData("a.PNG", "text/html", "image/png", "image")]
    [InlineData("a.svg", "image/svg+xml", "image/svg+xml", "other")]
    [InlineData("a.mov", "", "video/quicktime", "video")]
    [InlineData("a.mp3", null, "audio/mpeg", "audio")]
    [InlineData("a.xyz", "Audio/X-Test", "audio/x-test", "audio")]
    [InlineData("a.xyz", "nonsense", "application/octet-stream", "other")]
    public void The_type_of_a_file(string name, string? reported, string contentType, string mediaType)
    {
        Assert.Equal(contentType, MediaFiles.ContentType(name, reported));
        Assert.Equal(mediaType, MediaFiles.MediaType(contentType));
    }

    [Fact]
    public void A_bible_needs_a_new_translation_id()
    {
        var form = new BibleForm { TranslationId = "inv-1", Name = "Invented", Language = "en" };
        Assert.Empty(form.Validate(["OTHER"]));
        Assert.Single(form.Validate(["INV-1"]));
        form.TranslationId = "in valid";
        Assert.Single(form.Validate([]));
    }

    [Fact]
    public void The_form_keeps_the_blocks_of_a_theme()
    {
        ThemePayload stored = ThemePayload.From(ThemeTemplates.For(ThemeKind.Bible)[0].Theme with { HideVerseNumbers = true });
        ThemeEditModel model = ThemeEditModel.From(stored);
        Assert.True(model.HasBlocks);
        Assert.Empty(model.Validate());
        Assert.Equal(CentralJson.ContentHash(ItemKinds.Theme, stored), CentralJson.ContentHash(ItemKinds.Theme, model.ToPayload()));

        model.Name = "Renamed";
        model.BackgroundColor = "#101010";
        Theme changed = model.ToPayload().Theme;
        Assert.Equal(("Renamed", "#101010", ThemeKind.Bible, true), (changed.Name, changed.BackgroundColor, changed.Kind, changed.HideVerseNumbers));
        Assert.Equal(stored.Theme.Blocks!, changed.Blocks!);
    }

    [Fact]
    public void A_preview_of_blocks_holds_nothing_that_was_typed_freely()
    {
        const string Attack = "red;background:url(//example.org/)";
        ThemeBlock block = ThemeTemplates.NewBlock(ThemeBlockContent.Text) with { FillColor = Attack, BorderColor = Attack, BorderWidth = 3 };
        string css = ThemePreviewStyle.Block(block with { Style = block.Style! with { Color = Attack, FontFamily = Attack } });
        Assert.DoesNotContain("example.org", css, StringComparison.Ordinal);
    }
}
