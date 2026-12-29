// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Domain.ThemeEditing;

/// <summary>The invented texts of a sample slide, in the language of the user.</summary>
public sealed record ThemeSampleTexts
{
    /// <summary>Title.</summary>
    public required string Title { get; init; }

    /// <summary>Subtitle.</summary>
    public required string Subtitle { get; init; }

    /// <summary>Some lines of text.</summary>
    public required string Text { get; init; }

    /// <summary>A footer line.</summary>
    public required string Footer { get; init; }

    /// <summary>A Bible reference.</summary>
    public required string Reference { get; init; }

    /// <summary>The name of a translation.</summary>
    public required string Translation { get; init; }

    /// <summary>A verse.</summary>
    public required string VerseA { get; init; }

    /// <summary>The verse after it.</summary>
    public required string VerseB { get; init; }

    /// <summary>The author of a song.</summary>
    public required string Author { get; init; }

    /// <summary>The copyright line of a song.</summary>
    public required string Copyright { get; init; }
}

/// <summary>
/// Slides with invented text for the pictures of themes. They come from the same generator as real slides, so the lines per slide
/// and the options for verses show as they will be.
/// </summary>
public static class ThemeSample
{
    /// <summary>A sample slide for a theme.</summary>
    /// <param name="theme">The theme.</param>
    /// <param name="texts">The texts.</param>
    /// <param name="titleSlide">A title slide instead of a slide with text.</param>
    /// <param name="longText">More text, to see whether it still fits.</param>
    public static Slide For(Theme theme, ThemeSampleTexts texts, bool titleSlide = false, bool longText = false)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(texts);
        if (titleSlide || theme.Kind == ThemeKind.Presentation)
        {
            string head = "# " + texts.Title + "\n## " + texts.Subtitle;
            string body = titleSlide ? string.Empty : "\n" + Text(texts, longText ? 3 : 1);
            Slide text = SlideGenerator.ForTextSlides(new TextSlidesItem(string.Empty, [head + body]))[0];
            return Complete(text with { Fields = text.Fields! with { Count = 4 } }, theme, texts);
        }

        if (theme.Kind == ThemeKind.Bible)
        {
            var bible = new Bible("sample", texts.Translation, "en", null);
            BibleVerse[] verses = [.. Enumerable.Range(0, longText ? 6 : 2).Select(i => new BibleVerse(1, 1, 2 + i, i % 2 == 0 ? texts.VerseA : texts.VerseB))];
            Slide slide = SlideGenerator.ForPassage(new BiblePassage(bible, new BibleReference(1, 1, 2, 1, 2 + verses.Length - 1), verses), theme)[0];
            return slide with
            {
                Label = texts.Reference,
                Footer = theme.FooterEnabled ? $"{texts.Reference} ({texts.Translation})" : null,
                Fields = slide.Fields! with { Reference = texts.Reference, Count = 4 },
            };
        }

        var song = new Song
        {
            Title = texts.Title,
            Authors = [texts.Author],
            Copyright = texts.Copyright,
            Sections = [new SongSection(SectionKind.Verse, 1, Text(texts, longText ? 6 : 1).Split('\n'))],
        };
        Slide sung = SlideGenerator.ForSong(song, null, theme)[0];
        return Complete(sung with { Fields = sung.Fields! with { Count = 4 } }, theme, texts);
    }

    /// <summary>A general theme can have any block, so its sample has something for all of them.</summary>
    private static Slide Complete(Slide slide, Theme theme, ThemeSampleTexts texts) => theme.Kind != ThemeKind.General ? slide : slide with
    {
        Footer = theme.FooterEnabled ? slide.Footer ?? texts.Footer : null,
        Fields = slide.Fields! with
        {
            Subtitle = slide.Fields.Subtitle ?? texts.Subtitle,
            Authors = slide.Fields.Authors ?? texts.Author,
            Copyright = slide.Fields.Copyright ?? texts.Copyright,
            Reference = texts.Reference,
            Translation = texts.Translation,
        },
    };

    private static string Text(ThemeSampleTexts texts, int times) => string.Join('\n', Enumerable.Repeat(texts.Text.Replace("\r\n", "\n", StringComparison.Ordinal), times));
}
