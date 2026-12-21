// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Pfc.Domain;

namespace Pfc.Import;

/// <summary>The kind of file a licensed user downloads from CCLI SongSelect.</summary>
public enum SongSelectFormat
{
    /// <summary>The lyrics download (plain text).</summary>
    LyricsText,

    /// <summary>The "SongSelect Import File" (<c>.usr</c>).</summary>
    Usr,

    /// <summary>The chord sheet in ChordPro notation.</summary>
    ChordPro,
}

/// <summary>A song read from a SongSelect download.</summary>
/// <param name="Song">The song, ready to store (id 0, source key <c>ccli:&lt;number&gt;</c> when the file names a number).</param>
/// <param name="Format">The format the file had.</param>
/// <param name="Key">Musical key, when the file states one (not stored in the library).</param>
/// <param name="Tempo">Tempo, when the file states one (not stored in the library).</param>
/// <param name="Themes">Themes of the song, when the file lists them (not stored in the library).</param>
public sealed record SongSelectSong(Song Song, SongSelectFormat Format, string? Key, string? Tempo, IReadOnlyList<string> Themes)
{
    /// <summary>True when the file carried a CCLI song number.</summary>
    public bool HasCcliNumber => !string.IsNullOrEmpty(Song.CcliNumber);
}

/// <summary>
/// Reads the files a signed-in SongSelect user downloads (lyrics text, <c>.usr</c>, ChordPro) into a <see cref="Song"/>.
/// The parser only reads files and text the user hands over; it never talks to the SongSelect site.
/// </summary>
public static partial class SongSelectFile
{
    /// <summary>Files larger than this are not SongSelect downloads.</summary>
    public const int MaxFileBytes = 512 * 1024;

    /// <summary>The source key of a song with this CCLI song number.</summary>
    public static string SourceKeyFor(string ccliNumber) => "ccli:" + ccliNumber;

    /// <summary>The file extensions of SongSelect downloads (lower case, with the dot).</summary>
    public static IReadOnlyList<string> Extensions { get; } = [".txt", ".usr", ".pro", ".chordpro", ".cho", ".chopro", ".crd"];

    /// <summary>True when the file name has one of the <see cref="Extensions"/>.</summary>
    public static bool HasKnownExtension(string path) =>
        Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Reads a file. Returns null when it is too large, unreadable as text or not a song.</summary>
    public static async Task<SongSelectSong?> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length == 0 || info.Length > MaxFileBytes)
        {
            return null;
        }

        byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return TryParse(Decode(bytes), Path.GetFileName(path), out SongSelectSong? song) ? song : null;
    }

    /// <summary>Decodes file bytes: UTF-8 or UTF-16 by byte order mark, UTF-8 without one, Latin-1 when that is not valid.</summary>
    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
        {
            Encoding utf16 = bytes[0] == 0xFF ? Encoding.Unicode : Encoding.BigEndianUnicode;
            return utf16.GetString(bytes[2..]);
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            bytes = bytes[3..];
        }

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    /// <summary>Parses the text of a download (or the text the user copied from the lyrics page).</summary>
    /// <param name="text">The text.</param>
    /// <param name="fileName">The file name, used to pick the format; null = decide from the text.</param>
    /// <param name="song">The song, when the text is one.</param>
    public static bool TryParse(string? text, string? fileName, out SongSelectSong? song)
    {
        song = null;
        if (string.IsNullOrWhiteSpace(text) || text.Contains('\0', StringComparison.Ordinal))
        {
            return false;
        }

        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string ext = fileName is null ? string.Empty : Path.GetExtension(fileName).ToLowerInvariant();
        if (ext == ".usr" || UsrHeader().IsMatch(text))
        {
            song = ParseUsr(text);
        }
        else if (ext is ".pro" or ".chordpro" or ".cho" or ".chopro" or ".crd" || ChordProDirective().IsMatch(text))
        {
            song = ParseChordPro(text);
        }
        else
        {
            song = ParseLyricsText(text, SongSelectFormat.LyricsText, null, null, null, [], null, null, []);
        }

        return song is not null;
    }

    // ------------------------------------------------------------------ lyrics text

    private static SongSelectSong? ParseLyricsText(
        string text,
        SongSelectFormat format,
        string? title,
        string? ccli,
        string? copyright,
        IReadOnlyList<string> authors,
        string? key,
        string? tempo,
        IReadOnlyList<string> themes)
    {
        List<string> lines = text.Split('\n').Select(l => l.Trim()).ToList();
        var copyrights = new List<string>();
        if (!string.IsNullOrWhiteSpace(copyright))
        {
            copyrights.Add(CleanCopyright(copyright));
        }

        // The footer: the song number line, the copyright lines, the notice and the licence number. Everything from the
        // authors line down is footer; the authors line is the last line of text above the song number.
        int songNumberLine = -1;
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            Match m = CcliSongNumber().Match(lines[i]);
            if (m.Success && !CcliLicenceNumber().IsMatch(lines[i]))
            {
                songNumberLine = i;
                ccli ??= m.Groups["n"].Value;
                break;
            }
        }

        int bodyEnd = lines.Count;
        if (songNumberLine >= 0)
        {
            bodyEnd = songNumberLine;
            int above = songNumberLine - 1;
            while (above >= 0 && lines[above].Length == 0)
            {
                above--;
            }

            // The authors stand next to the song number as a line of their own: directly below it, or else directly above it.
            // Authors that are already known (a directive, a field) leave the text alone.
            int below = songNumberLine + 1;
            if (authors.Count == 0 && below < lines.Count && lines[below].Length > 0 && !IsFooterLine(lines[below]))
            {
                authors = SplitAuthors(lines[below]);
            }
            else if (authors.Count == 0 && above > 0 && !IsFooterLine(lines[above]) && !TryLabel(lines[above], out _, out _, out _)
                && (above == songNumberLine - 1 || lines[above - 1].Length == 0))
            {
                authors = SplitAuthors(lines[above]);
                bodyEnd = above;
            }

            for (int i = songNumberLine + 1; i < lines.Count; i++)
            {
                if (CopyrightLine().IsMatch(lines[i]))
                {
                    copyrights.Add(CleanCopyright(lines[i]));
                }
            }
        }

        // Footer lines that stand loose in the text (a copied page, a chord sheet) never become lyrics.
        var body = new List<string>(bodyEnd);
        for (int i = 0; i < bodyEnd; i++)
        {
            string line = lines[i];
            if (IsFooterLine(line) && !PublicDomain().IsMatch(line))
            {
                if (CopyrightLine().IsMatch(line))
                {
                    copyrights.Add(CleanCopyright(line));
                }

                continue;
            }

            body.Add(line);
        }

        if (title is null)
        {
            int first = body.FindIndex(l => l.Length > 0);
            if (first < 0)
            {
                return null;
            }

            title = body[first];
            body.RemoveRange(0, first + 1);
        }

        List<SongSection> sections = BuildSections(body);
        title = title.Trim();
        if (title.Length == 0 || title.Length > 200 || sections.Count == 0)
        {
            return null;
        }

        string? joined = copyrights.Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() is { Length: > 0 } list
            ? string.Join("; ", list)
            : null;
        var song = new Song
        {
            Title = title,
            Authors = authors,
            Copyright = joined,
            CcliNumber = ccli,
            Sections = sections,
            SourceKey = ccli is null ? null : SourceKeyFor(ccli),
        };
        return new SongSelectSong(song, format, key, tempo, themes);
    }

    private static bool IsFooterLine(string line) =>
        line.Length > 0 && (CcliSongNumber().IsMatch(line) || CcliLicenceNumber().IsMatch(line) || CopyrightLine().IsMatch(line) || NoticeLine().IsMatch(line));

    private static string CleanCopyright(string line) =>
        CopyrightPrefix().Replace(line.Trim(), string.Empty).Trim();

    /// <summary>Splits an authors line on <c>|</c>, <c>;</c> and <c>,</c>.</summary>
    public static IReadOnlyList<string> SplitAuthors(string? line) =>
        (line ?? string.Empty).Split(['|', ';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(a => a.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    // ------------------------------------------------------------------ sections

    private static bool TryLabel(string line, out SectionKind kind, out int? number, out string? custom)
    {
        kind = SectionKind.Verse;
        number = null;
        custom = null;

        // A label is a short line. Runs of white space are collapsed first, which also keeps the patterns from backtracking.
        line = Spaces().Replace(line.Trim(), " ");
        if (line.Length is 0 or > 40)
        {
            return false;
        }

        // "Verse 1a" names the same section as "Verse 1".
        line = LetterSuffix().Replace(line, "$1");
        if (LyricsParser.TryParseLabel(line, out kind, out number, out custom))
        {
            if (kind == SectionKind.Other)
            {
                custom = TitleCase(line);
            }

            return true;
        }

        Match m = ExtraLabel().Match(line);
        if (!m.Success)
        {
            return false;
        }

        number = m.Groups["num"].Success && int.TryParse(m.Groups["num"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > 0 ? n : null;
        string word = m.Groups["word"].Value.ToLowerInvariant().Replace(" ", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        switch (word)
        {
            case "refrain":
                kind = SectionKind.Chorus;
                custom = null;
                break;
            case "strophe":
                kind = SectionKind.Verse;
                custom = null;
                break;
            default:
                kind = SectionKind.Other;
                custom = TitleCase(m.Groups["word"].Value);
                break;
        }

        return true;
    }

    private static string TitleCase(string label)
    {
        string word = LabelDecoration().Replace(label, string.Empty).Trim();
        return word.Length == 0 ? "Other" : char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant();
    }

    private static List<SongSection> BuildSections(List<string> lines)
    {
        var sections = new List<SongSection>();
        var current = new List<string>();
        (SectionKind Kind, int? Number, string? Custom)? pending = null;
        int maxVerse = 0;
        bool anyLabel = lines.Any(l => l.Length > 0 && TryLabel(l, out _, out _, out _));

        void Finish()
        {
            if (current.Count == 0)
            {
                return;
            }

            string[] text = current.ToArray();
            current.Clear();
            bool labelled = pending is not null;
            SectionKind kind = pending?.Kind ?? SectionKind.Verse;
            int? requested = pending?.Number;
            string? custom = pending?.Custom;
            pending = null;

            // In a text with labels, a block without one is a further stanza of the section above it.
            if (!labelled && anyLabel && sections.Count > 0)
            {
                SongSection last = sections[^1];
                sections[^1] = last with { Lines = [.. last.Lines, .. text] };
                return;
            }

            // A section printed again with the same words (the chorus after every verse) is one section.
            if (sections.Any(s => s.Kind == kind && s.Lines.SequenceEqual(text)))
            {
                return;
            }

            int number = requested ?? (kind == SectionKind.Verse ? maxVerse + 1 : 1);
            while (sections.Any(s => s.Kind == kind && s.Number == number && s.CustomName == NameFor(kind, custom, number)))
            {
                number++;
            }

            if (kind == SectionKind.Verse)
            {
                maxVerse = Math.Max(maxVerse, number);
            }

            sections.Add(new SongSection(kind, number, text, NameFor(kind, custom, number)));
        }

        foreach (string line in lines)
        {
            if (line.Length == 0)
            {
                Finish();
            }
            else if (TryLabel(line, out SectionKind k, out int? n, out string? custom))
            {
                Finish();
                pending = (k, n, custom);
            }
            else
            {
                current.Add(line);
            }
        }

        Finish();
        return sections;
    }

    // A section of kind Other is labelled by its name alone, so the number goes into the name ("Interlude 2").
    private static string? NameFor(SectionKind kind, string? custom, int number) =>
        kind != SectionKind.Other ? null : number > 1 ? $"{custom ?? "Other"} {number.ToString(CultureInfo.InvariantCulture)}" : custom ?? "Other";

    // ------------------------------------------------------------------ .usr

    private static SongSelectSong? ParseUsr(string text)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? ccli = null;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            Match header = UsrSongHeader().Match(line);
            if (header.Success)
            {
                ccli = header.Groups["n"].Value;
                continue;
            }

            int eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0 && !line.StartsWith('['))
            {
                fields[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
        }

        if (!fields.TryGetValue("Title", out string? title) || !fields.TryGetValue("Words", out string? words))
        {
            return null;
        }

        string[] labels = fields.TryGetValue("Fields", out string? f) ? f.Split("/t") : [];
        string[] blocks = words.Split("/t");
        var body = new StringBuilder();
        for (int i = 0; i < blocks.Length; i++)
        {
            if (i < labels.Length && labels[i].Trim().Length > 0)
            {
                body.Append(labels[i].Trim()).Append('\n');
            }

            body.Append(blocks[i].Replace("/n", "\n", StringComparison.Ordinal).Trim('\n', ' ')).Append("\n\n");
        }

        string? copyright = fields.GetValueOrDefault("Copyright");
        if (fields.TryGetValue("Admin", out string? admin) && admin.Length > 0)
        {
            copyright = string.IsNullOrWhiteSpace(copyright) ? admin : $"{copyright} (Admin. {admin})";
        }

        string[] themes = fields.TryGetValue("Themes", out string? t)
            ? t.Split("/t", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];
        return ParseLyricsText(
            body.ToString(),
            SongSelectFormat.Usr,
            title,
            ccli,
            copyright,
            SplitAuthors(fields.GetValueOrDefault("Author")),
            NullIfEmpty(fields.GetValueOrDefault("Keys")),
            null,
            themes);
    }

    // ------------------------------------------------------------------ ChordPro

    private static SongSelectSong? ParseChordPro(string text)
    {
        string? title = null;
        string? ccli = null;
        string? key = null;
        string? tempo = null;
        var copyright = new List<string>();
        var authors = new List<string>();
        var body = new StringBuilder();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith('#'))
            {
                continue;
            }

            Match d = ChordProDirectiveLine().Match(line);
            if (d.Success)
            {
                string name = d.Groups["name"].Value.ToLowerInvariant();
                string value = d.Groups["value"].Value.Trim();
                switch (name)
                {
                    case "title" or "t":
                        title ??= value;
                        break;
                    case "artist" or "composer" or "lyricist" or "author":
                        authors.AddRange(SplitAuthors(value));
                        break;
                    case "copyright":
                        copyright.Add(CleanCopyright(value));
                        break;
                    case "ccli":
                        ccli ??= Digits().Match(value) is { Success: true } m ? m.Value : null;
                        break;
                    case "key":
                        key ??= NullIfEmpty(value);
                        break;
                    case "tempo":
                        tempo ??= NullIfEmpty(value);
                        break;
                    case "comment" or "c" or "ci" or "comment_italic":
                        // SongSelect writes the section names as comments.
                        if (TryLabel(value, out _, out _, out _))
                        {
                            body.Append('\n').Append(value).Append('\n');
                        }

                        break;
                    case "start_of_verse" or "sov":
                        body.Append('\n').Append(value.Length > 0 ? value : "Verse").Append('\n');
                        break;
                    case "start_of_chorus" or "soc":
                        body.Append('\n').Append(value.Length > 0 ? value : "Chorus").Append('\n');
                        break;
                    case "start_of_bridge" or "sob":
                        body.Append('\n').Append(value.Length > 0 ? value : "Bridge").Append('\n');
                        break;
                    case "end_of_verse" or "eov" or "end_of_chorus" or "eoc" or "end_of_bridge" or "eob":
                        body.Append('\n');
                        break;
                    default:
                        break;
                }

                continue;
            }

            if (line.Length > 2 && line[0] == '[' && line[^1] == ']' && TryLabel(line[1..^1], out _, out _, out _))
            {
                // A section heading written between brackets is not a chord.
                body.Append('\n').Append(line[1..^1]).Append('\n');
                continue;
            }

            bool hadChords = line.Contains('[', StringComparison.Ordinal);
            string words = Spaces().Replace(Chord().Replace(line, string.Empty), " ").Trim();
            if (words.Length == 0 && hadChords)
            {
                // A line of chords only (an instrumental bar) carries no text.
                continue;
            }

            body.Append(words).Append('\n');
        }

        return ParseLyricsText(
            body.ToString(),
            SongSelectFormat.ChordPro,
            title,
            ccli,
            copyright.Count > 0 ? string.Join("; ", copyright) : null,
            authors.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            key,
            tempo,
            []);
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // ------------------------------------------------------------------ patterns

    // "CCLI Song # 1234567", "CCLI Song Number 1234567", "CCLI-liednummer 1234567", "CCLI Song No. 1234567".
    [GeneratedRegex(@"^CCLI[\s\-]*(song|lied|liednummer|titel|nr|nummer|no|number|#)[\w\s\-.:#]{0,24}?(?<n>\d{1,9})\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CcliSongNumber();

    // Any CCLI line that speaks of a licence ("License", "Licence", "licentie", "Lizenz") carries the licence number, never the song number.
    [GeneratedRegex(@"^CCLI\b.{0,40}li[cz]en", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CcliLicenceNumber();

    [GeneratedRegex(@"^(©|\(c\)\s|copyright\b|public domain\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CopyrightLine();

    [GeneratedRegex(@"^((©|\(c\)|copyright)\s*:?\s*)+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CopyrightPrefix();

    [GeneratedRegex(@"^public domain\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PublicDomain();

    [GeneratedRegex(@"SongSelect|www\.ccli\.com", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoticeLine();

    [GeneratedRegex(@"^[\[\(]?\s*(?<word>refrain|strophe|interlude|instrumental|misc|turnaround|vamp|spoken|post[\s\-]?chorus|rap|descant|tussenspel|instrumentaal)\s*(?<num>\d{1,2})?\s*[:.\-]?\s*[\]\)]?\s*(?:\([^)]*\))?\s*(?:x\d+|\d+x)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExtraLabel();

    [GeneratedRegex(@"[\[\]\(\):.\d]|x\d+|\d+x", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LabelDecoration();

    [GeneratedRegex(@"^\s*\[File\]\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex UsrHeader();

    [GeneratedRegex(@"^\[S\s+A?(?<n>\d{1,9})\]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UsrSongHeader();

    [GeneratedRegex(@"^\s*\{\s*(title|t|artist|ccli|key|comment|c|start_of_\w+|so[vcb])\s*[:}]", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ChordProDirective();

    [GeneratedRegex(@"^\{\s*(?<name>[A-Za-z_]+)\s*(?::\s*(?<value>.*?))?\s*\}$", RegexOptions.CultureInvariant)]
    private static partial Regex ChordProDirectiveLine();

    [GeneratedRegex(@"\[[^\]\n]{0,24}\]", RegexOptions.CultureInvariant)]
    private static partial Regex Chord();

    [GeneratedRegex(@"(\d)[a-d]\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LetterSuffix();

    [GeneratedRegex(@"\s{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\d{1,9}", RegexOptions.CultureInvariant)]
    private static partial Regex Digits();
}
