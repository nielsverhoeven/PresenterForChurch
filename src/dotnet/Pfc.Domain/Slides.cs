// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;

namespace Pfc.Domain;

/// <summary>One generated slide.</summary>
/// <param name="Label">Label shown in the slide grid: V1, V1b, R, "John 3:16–18", ...</param>
/// <param name="Text">The slide text; lines separated by '\n'.</param>
/// <param name="Footer">Footer line (copyright/CCLI or Bible reference); null when the theme hides it.</param>
/// <param name="ImagePath">Full-screen image (image items); the text is then empty.</param>
/// <param name="Section">Section kind for songs (used for section jumps); null for other items.</param>
/// <param name="SectionNumber">Section number for songs.</param>
public sealed record Slide(
    string Label,
    string Text,
    string? Footer = null,
    string? ImagePath = null,
    SectionKind? Section = null,
    int SectionNumber = 0);

/// <summary>Settings that influence slide generation.</summary>
/// <param name="CcliLicenceNumber">The church's CCLI licence number; null when not configured.</param>
public sealed record SlideOptions(string? CcliLicenceNumber = null);

/// <summary>Pure functions that turn content plus a theme into slides.</summary>
public static class SlideGenerator
{
    /// <summary>Song + arrangement + theme → slides. Long sections are split evenly: V1, V1b, V1c.</summary>
    public static IReadOnlyList<Slide> ForSong(Song song, string? arrangementName, Theme theme, SlideOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(song);
        ArgumentNullException.ThrowIfNull(theme);
        string? footer = theme.FooterEnabled ? SongFooter(song, options) : null;
        var slides = new List<Slide>();
        foreach (SongSection section in song.ResolveSections(arrangementName))
        {
            string[] lines = section.Lines.Select(l => l.TrimEnd()).Where(l => l.Length > 0).ToArray();
            if (lines.Length == 0)
            {
                continue;
            }

            int max = theme.MaxLinesPerSlide;
            int chunks = max > 0 ? (lines.Length + max - 1) / max : 1;
            int size = (lines.Length + chunks - 1) / chunks;
            for (int i = 0; i < chunks; i++)
            {
                string label = i == 0 ? section.Label : section.Label + ChunkSuffix(i);
                string text = string.Join('\n', lines.Skip(i * size).Take(size));
                slides.Add(new Slide(label, text, footer, null, section.Kind, section.Number));
            }
        }

        return slides;
    }

    /// <summary>The footer of song slides: title, authors, copyright and the CCLI numbers.</summary>
    public static string? SongFooter(Song song, SlideOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(song);
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(song.Title))
        {
            parts.Add(song.Title.Trim());
        }

        string authors = string.Join(", ", song.Authors.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()));
        if (authors.Length > 0)
        {
            parts.Add(authors);
        }

        if (!string.IsNullOrWhiteSpace(song.Copyright))
        {
            string c = song.Copyright.Trim();
            bool hasSymbol = c.StartsWith('©') || c.StartsWith("(c)", StringComparison.OrdinalIgnoreCase)
                || c.StartsWith("copyright", StringComparison.OrdinalIgnoreCase);
            parts.Add(hasSymbol ? c : "© " + c);
        }

        if (!string.IsNullOrWhiteSpace(song.CcliNumber))
        {
            string ccli = "CCLI song # " + song.CcliNumber.Trim();
            if (!string.IsNullOrWhiteSpace(options?.CcliLicenceNumber))
            {
                ccli += " / licence # " + options!.CcliLicenceNumber!.Trim();
            }

            parts.Add(ccli);
        }

        return parts.Count == 0 ? null : string.Join(" | ", parts);
    }

    /// <summary>Passage + theme → slides, split on verse boundaries. The label is the reference of the slide.</summary>
    public static IReadOnlyList<Slide> ForPassage(BiblePassage passage, Theme theme)
    {
        ArgumentNullException.ThrowIfNull(passage);
        ArgumentNullException.ThrowIfNull(theme);
        var slides = new List<Slide>();
        var current = new List<BibleVerse>();
        int currentLines = 0;
        int perLine = Math.Max(10, theme.ApproxCharsPerLine);

        void Flush()
        {
            if (current.Count == 0)
            {
                return;
            }

            BibleVerse first = current[0];
            BibleVerse last = current[^1];
            var range = new BibleReference(first.Book, first.Chapter, first.Verse, last.Chapter, last.Verse);
            string label = range.Format(passage.Bible.Language);
            string text = string.Join('\n', current.Select(v => v.Verse.ToString(CultureInfo.InvariantCulture) + " " + v.Text.Trim()));
            string? footer = theme.FooterEnabled ? $"{label} ({passage.Bible.Name})" : null;
            slides.Add(new Slide(label, text, footer));
            current.Clear();
            currentLines = 0;
        }

        foreach (BibleVerse verse in passage.Verses.OrderBy(v => v.Chapter).ThenBy(v => v.Verse))
        {
            int lines = Math.Max(1, (verse.Text.Length + 4 + perLine - 1) / perLine);
            if (current.Count > 0 && theme.MaxLinesPerSlide > 0 && currentLines + lines > theme.MaxLinesPerSlide)
            {
                Flush();
            }

            current.Add(verse);
            currentLines += lines;
        }

        Flush();
        return slides;
    }

    /// <summary>Free text slides: one slide per entry.</summary>
    public static IReadOnlyList<Slide> ForTextSlides(TextSlidesItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Slides
            .Select((text, i) => new Slide((i + 1).ToString(CultureInfo.InvariantCulture), text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim('\n')))
            .ToArray();
    }

    /// <summary>One full-screen image slide.</summary>
    public static IReadOnlyList<Slide> ForImage(ImageItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return [new Slide(item.Title ?? System.IO.Path.GetFileNameWithoutExtension(item.Path), string.Empty, null, item.Path)];
    }

    private static string ChunkSuffix(int index) => index <= 25 ? ((char)('a' + index)).ToString() : index.ToString(CultureInfo.InvariantCulture);
}
