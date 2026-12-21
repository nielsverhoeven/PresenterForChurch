// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;

namespace Pfc.Import;

/// <summary>A small, tolerant RTF to plain text reader (no third-party RTF library).</summary>
public static class RtfReader
{
    private static readonly HashSet<string> SkippedDestinations = new(StringComparer.Ordinal)
    {
        "fonttbl", "colortbl", "stylesheet", "info", "pict", "header", "footer", "headerl", "headerr", "headerf", "footerl", "footerr", "footerf",
        "footnote", "listtable", "listoverridetable", "rsidtbl", "generator", "expandedcolortbl", "themedata", "colorschememapping",
        "latentstyles", "datastore", "xmlnstbl", "object", "shpinst", "fldinst", "private", "revtbl", "pgptbl", "mmathPr", "wgrffmtfilter",
    };

    private struct Group
    {
        public int Uc;
        public bool Skip;

        /// <summary>The font in effect (<c>\fN</c>), or -1 for the document's default font (<c>\deffN</c>).</summary>
        public int Font;

        /// <summary>True inside the font table, where <c>\fN</c> declares a font instead of selecting one.</summary>
        public bool InFontTable;

        /// <summary>The font being declared in the font table.</summary>
        public int TableFont;
    }

    /// <summary>What the header tells about fonts: the default font and each font's <c>\fcharset</c>.</summary>
    private sealed class Fonts
    {
        public int Default;
        public Dictionary<int, int> Charsets { get; } = [];
    }

    /// <summary>
    /// The Windows code page of an RTF <c>\fcharset</c> value, or 0 when the font simply uses the document's <c>\ansicpg</c>
    /// (charset 0 = ANSI, 1 = default, 2 = symbol, and unknown values).
    /// </summary>
    public static int CodePageOfCharset(int charset) => charset switch
    {
        77 => 10000, // Mac Roman
        78 => 10001, // Mac Japanese
        79 => 10003, // Mac Korean
        80 => 10008, // Mac simplified Chinese
        81 => 10002, // Mac traditional Chinese
        83 => 10005, // Mac Hebrew
        84 => 10004, // Mac Arabic
        85 => 10006, // Mac Greek
        86 => 10081, // Mac Turkish
        87 => 10021, // Mac Thai
        88 => 10029, // Mac Central European
        89 => 10007, // Mac Cyrillic
        128 => 932,  // Shift-JIS
        129 => 949,  // Hangul
        130 => 1361, // Johab
        134 => 936,  // GB2312
        136 => 950,  // Big5
        161 => 1253, // Greek
        162 => 1254, // Turkish
        163 => 1258, // Vietnamese
        177 => 1255, // Hebrew
        178 => 1256, // Arabic
        186 => 1257, // Baltic
        204 => 1251, // Cyrillic
        222 => 874,  // Thai
        238 => 1250, // Central European
        254 => 437,  // PC 437
        255 => 850,  // OEM
        _ => 0,
    };

    /// <summary>Converts RTF to plain text with '\n' line breaks. Text that is not RTF is returned normalised.</summary>
    public static string ToPlainText(string? rtf)
    {
        if (string.IsNullOrEmpty(rtf))
        {
            return string.Empty;
        }

        string src = rtf;
        int start = src.IndexOf("{\\rtf", StringComparison.Ordinal);
        if (start < 0)
        {
            return Normalise(src);
        }

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var sb = new StringBuilder(src.Length / 2);
        var stack = new Stack<Group>();
        Group g = new() { Uc = 1, Font = -1 };
        var fonts = new Fonts();
        int codepage = 1252;
        var pending = new List<byte>();
        int skipChars = 0;
        int i = start;

        void FlushBytes()
        {
            if (pending.Count == 0)
            {
                return;
            }

            // The font of the text decides: a Central European or Cyrillic font names its own code page next to the document's \ansicpg.
            int font = g.Font >= 0 ? g.Font : fonts.Default;
            int cp = fonts.Charsets.TryGetValue(font, out int charset) && CodePageOfCharset(charset) is > 0 and var fromCharset ? fromCharset : codepage;
            sb.Append(Decode(pending, cp));
            pending.Clear();
        }

        while (i < src.Length)
        {
            char c = src[i];
            switch (c)
            {
                case '{':
                    FlushBytes();
                    stack.Push(g);
                    skipChars = 0;
                    i++;
                    break;
                case '}':
                    FlushBytes();
                    if (stack.Count > 0)
                    {
                        g = stack.Pop();
                    }

                    skipChars = 0;
                    i++;
                    break;
                case '\r':
                case '\n':
                    i++;
                    break;
                case '\\':
                    i = Control(src, i, ref g, ref codepage, ref skipChars, sb, pending, FlushBytes, fonts);
                    break;
                default:
                    FlushBytes();
                    if (skipChars > 0)
                    {
                        skipChars--;
                    }
                    else if (!g.Skip)
                    {
                        sb.Append(c);
                    }

                    i++;
                    break;
            }
        }

        FlushBytes();
        return Normalise(sb.ToString());
    }

    private static int Control(string s, int i, ref Group g, ref int codepage, ref int skipChars, StringBuilder sb, List<byte> pending, Action flush, Fonts fonts)
    {
        // s[i] == '\\'
        if (i + 1 >= s.Length)
        {
            return i + 1;
        }

        char n = s[i + 1];
        if (char.IsAsciiLetter(n))
        {
            int j = i + 1;
            while (j < s.Length && char.IsAsciiLetter(s[j]))
            {
                j++;
            }

            string word = s.Substring(i + 1, j - i - 1);
            int? param = null;
            int k = j;
            if (k < s.Length && (s[k] == '-' || char.IsAsciiDigit(s[k])))
            {
                int p = k;
                if (s[p] == '-')
                {
                    p++;
                }

                while (p < s.Length && char.IsAsciiDigit(s[p]))
                {
                    p++;
                }

                if (int.TryParse(s.AsSpan(k, p - k), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int v))
                {
                    param = v;
                }

                k = p;
            }

            if (k < s.Length && s[k] == ' ')
            {
                k++; // the delimiter space belongs to the control word
            }

            ApplyWord(word, param, ref g, ref codepage, ref skipChars, sb, flush, fonts);
            return k;
        }

        switch (n)
        {
            case '\'':
                if (i + 3 < s.Length && Uri.IsHexDigit(s[i + 2]) && Uri.IsHexDigit(s[i + 3]))
                {
                    if (skipChars > 0)
                    {
                        skipChars--;
                    }
                    else if (!g.Skip)
                    {
                        pending.Add(Convert.ToByte(s.Substring(i + 2, 2), 16));
                    }

                    return i + 4;
                }

                return i + 2;
            case '\\':
            case '{':
            case '}':
                flush();
                if (skipChars > 0)
                {
                    skipChars--;
                }
                else if (!g.Skip)
                {
                    sb.Append(n);
                }

                return i + 2;
            case '~':
                flush();
                if (!g.Skip)
                {
                    sb.Append(' ');
                }

                return i + 2;
            case '_':
                flush();
                if (!g.Skip)
                {
                    sb.Append('-');
                }

                return i + 2;
            case '*':
                g.Skip = true; // {\*\destination ...}: ignorable destination
                return i + 2;
            case '\r':
            case '\n':
                flush();
                if (!g.Skip)
                {
                    sb.Append('\n');
                }

                return i + 2;
            default:
                return i + 2; // \- (optional hyphen) and unknown symbols
        }
    }

    private static void ApplyWord(string word, int? param, ref Group g, ref int codepage, ref int skipChars, StringBuilder sb, Action flush, Fonts fonts)
    {
        if (SkippedDestinations.Contains(word))
        {
            g.Skip = true;
            g.InFontTable |= word == "fonttbl";
            return;
        }

        switch (word)
        {
            case "f" when g.InFontTable && param is { } declared:
                g.TableFont = declared;
                return;
            case "fcharset" when g.InFontTable && param is { } charset:
                fonts.Charsets[g.TableFont] = charset;
                return;
            case "deff" when param is { } defaultFont:
                fonts.Default = defaultFont;
                return;
            case "f" when !g.InFontTable && param is { } selected:
                // The text before this must still be decoded with the old font.
                flush();
                g.Font = selected;
                return;
        }

        switch (word)
        {
            case "uc":
                g.Uc = Math.Max(0, param ?? 1);
                return;
            case "ansicpg":
                if (param is > 0)
                {
                    codepage = param.Value;
                }

                return;
            case "ansi":
                codepage = 1252;
                return;
            case "mac":
                codepage = 10000;
                return;
            case "pc":
                codepage = 437;
                return;
            case "pca":
                codepage = 850;
                return;
        }

        if (g.Skip)
        {
            return;
        }

        flush();
        switch (word)
        {
            case "u":
                if (param is { } v)
                {
                    int cp = v < 0 ? v + 65536 : v;
                    sb.Append((char)cp);
                    skipChars = g.Uc;
                }

                break;
            case "par":
            case "line":
            case "sect":
            case "page":
                sb.Append('\n');
                break;
            case "tab":
                sb.Append('\t');
                break;
            case "emdash":
                sb.Append('—');
                break;
            case "endash":
                sb.Append('–');
                break;
            case "lquote":
                sb.Append('‘');
                break;
            case "rquote":
                sb.Append('’');
                break;
            case "ldblquote":
                sb.Append('“');
                break;
            case "rdblquote":
                sb.Append('”');
                break;
            case "bullet":
                sb.Append('•');
                break;
            case "emspace":
            case "enspace":
            case "qmspace":
                sb.Append(' ');
                break;
        }
    }

    private static string Decode(List<byte> bytes, int codepage)
    {
        byte[] arr = bytes.ToArray();
        try
        {
            return Encoding.GetEncoding(codepage).GetString(arr);
        }
        catch (ArgumentException)
        {
            return Encoding.Latin1.GetString(arr);
        }
        catch (NotSupportedException)
        {
            return Encoding.Latin1.GetString(arr);
        }
    }

    /// <summary>Normalises line breaks, trims trailing whitespace per line and collapses runs of blank lines to one.</summary>
    public static string Normalise(string text)
    {
        string t = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace('\u00A0', ' ').Replace("\u2028", "\n", StringComparison.Ordinal);
        var result = new List<string>();
        bool lastBlank = true;
        foreach (string raw in t.Split('\n'))
        {
            string line = raw.TrimEnd();
            if (line.Length == 0)
            {
                if (!lastBlank)
                {
                    result.Add(string.Empty);
                }

                lastBlank = true;
            }
            else
            {
                result.Add(line.TrimStart(' ', '\t').Length == 0 ? string.Empty : line.TrimStart(' ', '\t'));
                lastBlank = false;
            }
        }

        while (result.Count > 0 && result[^1].Length == 0)
        {
            result.RemoveAt(result.Count - 1);
        }

        return string.Join('\n', result);
    }
}
