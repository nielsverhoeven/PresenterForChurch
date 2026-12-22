// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Desktop.Resources;
using Pfc.Domain;

namespace Pfc.Desktop.ViewModels;

/// <summary>
/// Slides with invented text for the pictures of themes. They come from the same generator as real slides, so the lines per slide
/// and the options for verses show as they will be.
/// </summary>
public static class ThemeSamples
{
    /// <summary>The names of the kinds of themes.</summary>
    public static string KindName(ThemeKind kind) => Loc.Get("Edit.Theme.Kind." + kind);

    /// <summary>The name of what a block shows.</summary>
    public static string ContentName(ThemeBlockContent content) => Loc.Get("Edit.Theme.Block." + content);

    /// <summary>A sample slide for a theme.</summary>
    /// <param name="theme">The theme.</param>
    /// <param name="titleSlide">A title slide instead of a slide with text.</param>
    /// <param name="longText">More text, to see whether it still fits.</param>
    public static Slide For(Theme theme, bool titleSlide = false, bool longText = false)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (titleSlide || theme.Kind == ThemeKind.Presentation)
        {
            string head = "# " + Loc.Get("Edit.Theme.Sample.Title") + "\n## " + Loc.Get("Edit.Theme.Sample.Subtitle");
            string body = titleSlide ? string.Empty : "\n" + Text(longText ? 3 : 1);
            Slide text = SlideGenerator.ForTextSlides(new TextSlidesItem(string.Empty, [head + body]))[0];
            return Complete(text with { Fields = text.Fields! with { Count = 4 } }, theme);
        }

        if (theme.Kind == ThemeKind.Bible)
        {
            string reference = Loc.Get("Edit.Theme.Sample.Reference");
            string translation = Loc.Get("Edit.Theme.Sample.Translation");
            var bible = new Bible("sample", translation, Loc.Language, null);
            BibleVerse[] verses = [.. Enumerable.Range(0, longText ? 6 : 2).Select(i => new BibleVerse(1, 1, 2 + i, Loc.Get(i % 2 == 0 ? "Edit.Theme.Sample.VerseA" : "Edit.Theme.Sample.VerseB")))];
            Slide slide = SlideGenerator.ForPassage(new BiblePassage(bible, new BibleReference(1, 1, 2, 1, 2 + verses.Length - 1), verses), theme)[0];
            return slide with
            {
                Label = reference,
                Footer = theme.FooterEnabled ? $"{reference} ({translation})" : null,
                Fields = slide.Fields! with { Reference = reference, Count = 4 },
            };
        }

        var song = new Song
        {
            Title = Loc.Get("Edit.Theme.Sample.Title"),
            Authors = [Loc.Get("Edit.Theme.Sample.Author")],
            Copyright = Loc.Get("Edit.Theme.Sample.Copyright"),
            Sections = [new SongSection(SectionKind.Verse, 1, Text(longText ? 6 : 1).Split('\n'))],
        };
        Slide sung = SlideGenerator.ForSong(song, null, theme)[0];
        return Complete(sung with { Fields = sung.Fields! with { Count = 4 } }, theme);
    }

    /// <summary>A general theme can have any block, so its sample has something for all of them.</summary>
    private static Slide Complete(Slide slide, Theme theme) => theme.Kind != ThemeKind.General ? slide : slide with
    {
        Footer = theme.FooterEnabled ? slide.Footer ?? Loc.Get("Themes.SampleFooter") : null,
        Fields = slide.Fields! with
        {
            Subtitle = slide.Fields.Subtitle ?? Loc.Get("Edit.Theme.Sample.Subtitle"),
            Authors = slide.Fields.Authors ?? Loc.Get("Edit.Theme.Sample.Author"),
            Copyright = slide.Fields.Copyright ?? Loc.Get("Edit.Theme.Sample.Copyright"),
            Reference = Loc.Get("Edit.Theme.Sample.Reference"),
            Translation = Loc.Get("Edit.Theme.Sample.Translation"),
        },
    };

    private static string Text(int times) => string.Join('\n', Enumerable.Repeat(Loc.Get("Themes.Sample").Replace("\r\n", "\n", StringComparison.Ordinal), times));
}
