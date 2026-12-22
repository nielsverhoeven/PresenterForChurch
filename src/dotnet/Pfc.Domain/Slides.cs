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
/// <param name="Fields">The separate parts of the slide, for the blocks of a theme; null for slides made without them.</param>
public sealed record Slide(
    string Label,
    string Text,
    string? Footer = null,
    string? ImagePath = null,
    SectionKind? Section = null,
    int SectionNumber = 0,
    SlideFields? Fields = null);

/// <summary>The parts of a slide that a <see cref="ThemeBlock"/> can show. Null = the slide has no such part.</summary>
public sealed record SlideFields
{
    /// <summary>Song title, or the title line of a presentation slide.</summary>
    public string? Title { get; init; }

    /// <summary>Subtitle line of a presentation slide.</summary>
    public string? Subtitle { get; init; }

    /// <summary>
    /// The text of a presentation slide without its title and subtitle (empty for a title slide). Null when the slide has no such
    /// lines or is not a presentation slide: <see cref="Slide.Text"/> is then the whole text.
    /// </summary>
    public string? Body { get; init; }

    /// <summary>Authors of a song.</summary>
    public string? Authors { get; init; }

    /// <summary>Copyright line and CCLI numbers of a song.</summary>
    public string? Copyright { get; init; }

    /// <summary>Bible reference of the slide.</summary>
    public string? Reference { get; init; }

    /// <summary>Name of the Bible translation.</summary>
    public string? Translation { get; init; }

    /// <summary>Number of the slide within its item, from 1.</summary>
    public int Number { get; init; }

    /// <summary>Number of slides of the item.</summary>
    public int Count { get; init; }
}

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
        var fields = new SlideFields { Title = Trimmed(song.Title), Authors = SongAuthors(song), Copyright = SongCopyright(song, options) };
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
                slides.Add(new Slide(label, text, footer, null, section.Kind, section.Number, fields));
            }
        }

        return Numbered(slides);
    }

    /// <summary>The footer of song slides: title, authors, copyright and the CCLI numbers.</summary>
    public static string? SongFooter(Song song, SlideOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(song);
        string joined = string.Join(" | ", new[] { Trimmed(song.Title), SongAuthors(song), SongCopyright(song, options) }.Where(p => p is not null));
        return joined.Length == 0 ? null : joined;
    }

    private static string? Trimmed(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string? SongAuthors(Song song) =>
        Trimmed(string.Join(", ", song.Authors.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim())));

    /// <summary>The copyright line and the CCLI numbers of a song, or null when it has neither.</summary>
    private static string? SongCopyright(Song song, SlideOptions? options)
    {
        var parts = new List<string>();
        if (Trimmed(song.Copyright) is { } c)
        {
            bool hasSymbol = c.StartsWith('©') || c.StartsWith("(c)", StringComparison.OrdinalIgnoreCase)
                || c.StartsWith("copyright", StringComparison.OrdinalIgnoreCase);
            parts.Add(hasSymbol ? c : "© " + c);
        }

        if (Trimmed(song.CcliNumber) is { } number)
        {
            string ccli = "CCLI song # " + number;
            if (Trimmed(options?.CcliLicenceNumber) is { } licence)
            {
                ccli += " / licence # " + licence;
            }

            parts.Add(ccli);
        }

        return parts.Count == 0 ? null : string.Join(" | ", parts);
    }

    /// <summary>Gives every slide its number and the number of slides.</summary>
    private static Slide[] Numbered(List<Slide> slides) =>
        [.. slides.Select((s, i) => s with { Fields = (s.Fields ?? new SlideFields()) with { Number = i + 1, Count = slides.Count } })];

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
            string text = string.Join(theme.RunOnVerses ? ' ' : '\n',
                current.Select(v => theme.HideVerseNumbers ? v.Text.Trim() : v.Verse.ToString(CultureInfo.InvariantCulture) + " " + v.Text.Trim()));
            string? footer = theme.FooterEnabled ? $"{label} ({passage.Bible.Name})" : null;
            slides.Add(new Slide(label, text, footer, Fields: new SlideFields { Reference = label, Translation = passage.Bible.Name }));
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
        return Numbered(slides);
    }

    /// <summary>
    /// Free text slides: one slide per entry. A first line that starts with "# " is the title of the slide and a line after it that
    /// starts with "## " the subtitle; themes can place them in blocks of their own.
    /// </summary>
    public static IReadOnlyList<Slide> ForTextSlides(TextSlidesItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Numbered([.. item.Slides.Select((text, i) => TextSlide((i + 1).ToString(CultureInfo.InvariantCulture), text))]);
    }

    private static Slide TextSlide(string label, string source)
    {
        string text = source.Replace("\r\n", "\n", StringComparison.Ordinal).Trim('\n');
        string[] lines = text.Split('\n');
        if (Marked(lines[0], "# ") is not { } title)
        {
            return new Slide(label, text);
        }

        string? subtitle = lines.Length > 1 ? Marked(lines[1], "## ") : null;
        string body = string.Join('\n', lines.Skip(subtitle is null ? 1 : 2)).Trim('\n');
        string plain = string.Join('\n', new[] { title, subtitle, body }.Where(p => !string.IsNullOrEmpty(p)));
        return new Slide(label, plain, Fields: new SlideFields { Title = title, Subtitle = subtitle, Body = body });
    }

    private static string? Marked(string line, string mark) =>
        line.StartsWith(mark, StringComparison.Ordinal) ? Trimmed(line[mark.Length..]) : null;

    /// <summary>One full-screen image slide.</summary>
    public static IReadOnlyList<Slide> ForImage(ImageItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return [new Slide(item.Title ?? System.IO.Path.GetFileNameWithoutExtension(item.Path), string.Empty, null, item.Path)];
    }

    private static string ChunkSuffix(int index) => index <= 25 ? ((char)('a' + index)).ToString() : index.ToString(CultureInfo.InvariantCulture);
}
