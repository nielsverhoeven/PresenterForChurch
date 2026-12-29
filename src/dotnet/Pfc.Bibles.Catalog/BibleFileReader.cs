// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using System.Xml;
using Pfc.Domain;

namespace Pfc.Bibles;

/// <summary>
/// Streaming readers that turn an OSIS or USFX Bible file into verses for <c>BibleRepository.ImportVersesAsync</c>. Only the text of
/// the 66 books is kept: footnotes, cross-references, headings, introductions and other books are left out. A verse that the file
/// gives as a range ("9-10") is returned under its first number.
/// </summary>
public static class BibleFileReader
{
    /// <summary>Reads the verses of an OSIS or USFX file. Zefania files go through <c>BibleRepository.ImportZefaniaAsync</c>.</summary>
    /// <exception cref="XmlException">The file is not well-formed XML.</exception>
    public static IEnumerable<BibleVerse> Read(Stream xml, BibleFileFormat format)
    {
        ArgumentNullException.ThrowIfNull(xml);
        return format switch
        {
            BibleFileFormat.Osis => ReadOsis(xml),
            BibleFileFormat.Usfx => ReadUsfx(xml),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Only OSIS and USFX are read here."),
        };
    }

    /// <summary>Reads a USFX file: <c>book[@id]</c>, chapter milestones <c>c[@id]</c>, verse milestones <c>v[@id]</c> … <c>ve</c>.</summary>
    public static IEnumerable<BibleVerse> ReadUsfx(Stream xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        return ReadUsfxCore(xml);
    }

    /// <summary>
    /// Reads an OSIS file: verses as containers (<c>verse[@osisID]</c> around the text) or as milestones
    /// (<c>verse[@sID]</c> … <c>verse[@eID]</c>).
    /// </summary>
    public static IEnumerable<BibleVerse> ReadOsis(Stream xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        return ReadOsisCore(xml);
    }

    private static XmlReader Open(Stream xml) => XmlReader.Create(xml, new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        CloseInput = false,
    });

    private static IEnumerable<BibleVerse> ReadUsfxCore(Stream xml)
    {
        using XmlReader reader = Open(xml);
        var verse = new VerseBuilder();
        int book = 0;
        int chapter = 0;
        var seen = new HashSet<int>();
        var fromGreek = new HashSet<int>();
        while (!reader.EOF)
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    string name = reader.LocalName;
                    if (name == "book")
                    {
                        if (verse.Close() is { } done)
                        {
                            yield return done;
                        }

                        // Some Catholic Bibles hold Esther or Daniel only in the longer Greek form, under a code of its own.
                        string? code = reader.GetAttribute("id");
                        int greek = code switch { "ESG" => BookCodes.Find("EST"), "DAG" => BookCodes.Find("DAN"), _ => 0 };
                        // Whichever form comes first counts: the two number their verses differently and must not mix.
                        book = greek > 0 ? greek : BookCodes.Find(code);
                        chapter = 0;
                        if (book == 0 || (greek > 0 ? seen.Contains(book) : fromGreek.Contains(book)))
                        {
                            reader.Skip();
                            continue;
                        }

                        seen.Add(book);
                        if (greek > 0)
                        {
                            fromGreek.Add(book);
                        }
                    }
                    else if (name == "c")
                    {
                        if (verse.Close() is { } done)
                        {
                            yield return done;
                        }

                        chapter = LeadingNumber(reader.GetAttribute("id"));
                    }
                    else if (name == "v")
                    {
                        if (verse.Close() is { } done)
                        {
                            yield return done;
                        }

                        verse.Open(book, chapter, LeadingNumber(reader.GetAttribute("id")));
                    }
                    else if (name == "ve")
                    {
                        if (verse.Close() is { } done)
                        {
                            yield return done;
                        }
                    }
                    else if (name is "f" or "fe" or "ef" or "x" or "ex" or "rq")
                    {
                        verse.SkipNote();
                        reader.Skip();
                        continue;
                    }
                    else if (IsUsfxNonScripture(name, reader))
                    {
                        verse.Break();
                        reader.Skip();
                        continue;
                    }
                    else if (name == "d")
                    {
                        // A descriptive title (psalm heading, acrostic letter) ends the verse before it; a verse that starts
                        // inside the title is read as usual.
                        if (verse.Close() is { } done)
                        {
                            yield return done;
                        }
                    }
                    else if (name is "p" or "q" or "b" or "li" or "tr" or "tc" or "th")
                    {
                        verse.Break();
                    }

                    break;
                case XmlNodeType.EndElement:
                    if (reader.LocalName is "p" or "q" or "d" or "li" or "tr" or "tc" or "th")
                    {
                        verse.Break();
                    }
                    else if (reader.LocalName == "book" && verse.Close() is { } done)
                    {
                        yield return done;
                    }

                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                    verse.Append(reader.Value);
                    break;
            }

            reader.Read();
        }

        if (verse.Close() is { } last)
        {
            yield return last;
        }
    }

    // Headings, running titles, table-of-contents names, remarks, published numbers and figures;
    // and paragraphs whose style marks a title, heading, reference line, speaker label or introduction.
    private static bool IsUsfxNonScripture(string name, XmlReader reader)
    {
        if (name is "s" or "h" or "toc" or "id" or "ide" or "rem" or "r" or "sr" or "mr" or "ms" or "mt" or "cl" or "cp" or "ca" or "va"
            or "vp" or "fig" or "periph" or "sp" or "sd" or "languageCode" or "generated")
        {
            return true;
        }

        if (name is not ("p" or "q"))
        {
            return false;
        }

        string? style = reader.GetAttribute("sfm") ?? reader.GetAttribute("style");
        if (string.IsNullOrEmpty(style))
        {
            return false;
        }

        return style[0] is 'i' or 's'
               || style.StartsWith("mt", StringComparison.Ordinal) || style.StartsWith("ms", StringComparison.Ordinal)
               || style is "mr" or "r" or "d" or "qa" or "cl" or "cp" or "rem" or "h" || style.StartsWith("toc", StringComparison.Ordinal);
    }

    private static IEnumerable<BibleVerse> ReadOsisCore(Stream xml)
    {
        using XmlReader reader = Open(xml);
        var verse = new VerseBuilder();
        int containerDepth = -1;
        while (!reader.EOF)
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    string name = reader.LocalName;
                    if (name == "verse")
                    {
                        string? start = reader.GetAttribute("sID");
                        if (reader.GetAttribute("eID") is not null && start is null)
                        {
                            if (verse.Close() is { } ended)
                            {
                                yield return ended;
                            }
                        }
                        else if (start is not null || !reader.IsEmptyElement)
                        {
                            if (verse.Close() is { } done)
                            {
                                yield return done;
                            }

                            (int book, int chapter, int number) = ParseOsisId(reader.GetAttribute("osisID") ?? start);
                            verse.Open(book, chapter, number);
                            containerDepth = start is null ? reader.Depth : -1;
                        }
                    }
                    else if (name == "note")
                    {
                        verse.SkipNote();
                        reader.Skip();
                        continue;
                    }
                    else if (name is "title" or "header" or "head" or "figure" or "index")
                    {
                        verse.Break();
                        reader.Skip();
                        continue;
                    }
                    else if (name is "l" or "lb" or "lg" or "p" or "div" or "chapter" or "item" or "list" or "row" or "cell")
                    {
                        verse.Break();
                    }

                    break;
                case XmlNodeType.EndElement:
                    if (reader.LocalName == "verse" && reader.Depth == containerDepth)
                    {
                        containerDepth = -1;
                        if (verse.Close() is { } done)
                        {
                            yield return done;
                        }
                    }
                    else if (reader.LocalName is "l" or "lg" or "p" or "item" or "cell")
                    {
                        verse.Break();
                    }

                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                    verse.Append(reader.Value);
                    break;
            }

            reader.Read();
        }

        if (verse.Close() is { } last)
        {
            yield return last;
        }
    }

    // "Gen.1.1", "Bible:Gen.1.1", "Gen.1.1 Gen.1.2" (a range: first id), "Gen.1.1!a" (a part).
    private static (int Book, int Chapter, int Verse) ParseOsisId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return default;
        }

        ReadOnlySpan<char> first = id.AsSpan().Trim();
        int space = first.IndexOfAny(' ', '\t', '\n');
        if (space > 0)
        {
            first = first[..space];
        }

        int colon = first.IndexOf(':');
        if (colon >= 0)
        {
            first = first[(colon + 1)..];
        }

        int bang = first.IndexOf('!');
        if (bang >= 0)
        {
            first = first[..bang];
        }

        Span<Range> parts = stackalloc Range[4];
        if (first.Split(parts, '.') != 3)
        {
            return default;
        }

        return (BookCodes.Find(first[parts[0]].ToString()), LeadingNumber(first[parts[1]]), LeadingNumber(first[parts[2]]));
    }

    // "12", "9-10", "3a" → 12, 9, 3; anything else → 0.
    private static int LeadingNumber(ReadOnlySpan<char> text)
    {
        text = text.Trim();
        int n = 0;
        while (n < text.Length && char.IsAsciiDigit(text[n]))
        {
            n++;
        }

        return n is > 0 and <= 4 && int.TryParse(text[..n], NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : 0;
    }

    /// <summary>Collects the text of the verse that is open, with whitespace collapsed.</summary>
    private sealed class VerseBuilder
    {
        private const string Windows1252 =
            "€\0‚ƒ„…†‡ˆ‰Š‹Œ\0Ž\0\0‘’“”•–—˜™š›œ\0žŸ";

        private readonly StringBuilder _text = new();
        private int _book;
        private int _chapter;
        private int _verse;
        private bool _open;
        private bool _space;
        private bool _afterNote;

        public void Open(int book, int chapter, int verse)
        {
            _book = book;
            _chapter = chapter;
            _verse = verse;
            _open = book > 0 && chapter > 0 && verse > 0;
            _space = false;
            _afterNote = false;
            _text.Clear();
        }

        /// <summary>A block boundary (line, paragraph, heading): the text before and after it is separated by a space.</summary>
        public void Break()
        {
            if (_open)
            {
                _space = true;
                _afterNote = false;
            }
        }

        /// <summary>An inline note was left out: punctuation that follows it attaches to the word before it.</summary>
        public void SkipNote() => _afterNote = _open;

        public void Append(string value)
        {
            if (!_open)
            {
                return;
            }

            foreach (char raw in value)
            {
                // Windows-1252 punctuation that a source decoded as C1 control characters (U+0080–U+009F).
                char ch = raw is >= '\u0080' and <= '\u009F' ? Windows1252[raw - 0x80] : raw;
                if (ch == '\0')
                {
                    continue;
                }

                if (char.IsWhiteSpace(ch))
                {
                    _space = true;
                    continue;
                }

                if (_space && _text.Length > 0 && !(_afterNote && ch is ',' or '.' or ';' or ':' or '!' or '?' or ')' or '”'))
                {
                    _text.Append(' ');
                }

                _space = false;
                _afterNote = false;
                _text.Append(ch);
            }
        }

        public BibleVerse? Close()
        {
            if (!_open)
            {
                return null;
            }

            _open = false;
            if (_text.Length == 0)
            {
                return null;
            }

            // Some source files carry escaped presentation tags inside the text.
            string text = _text.ToString();
            if (text.Contains('<', StringComparison.Ordinal))
            {
                text = text.Replace("<b>", string.Empty, StringComparison.OrdinalIgnoreCase).Replace("</b>", string.Empty, StringComparison.OrdinalIgnoreCase)
                    .Replace("<i>", string.Empty, StringComparison.OrdinalIgnoreCase).Replace("</i>", string.Empty, StringComparison.OrdinalIgnoreCase);
            }

            // Converted files often leave a space between a word and its comma or full stop (not before an ellipsis).
            if (text.Contains(" ,", StringComparison.Ordinal) || text.Contains(" .", StringComparison.Ordinal))
            {
                _text.Clear();
                for (int i = 0; i < text.Length; i++)
                {
                    bool strayed = text[i] == ' ' && i > 0 && i + 1 < text.Length && text[i + 1] is ',' or '.' && char.IsLetterOrDigit(text[i - 1])
                                   && (i + 2 >= text.Length || !(text[i + 2] is '.' || char.IsLetterOrDigit(text[i + 2])));
                    if (!strayed)
                    {
                        _text.Append(text[i]);
                    }
                }

                text = _text.ToString();
            }

            return new BibleVerse(_book, _chapter, _verse, text);
        }
    }
}
