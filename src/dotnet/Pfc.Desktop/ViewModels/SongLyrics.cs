// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using Pfc.Desktop.Resources;
using Pfc.Domain;

namespace Pfc.Desktop.ViewModels;

/// <summary>One section found in the lyrics text.</summary>
/// <param name="Kind">Kind of section.</param>
/// <param name="Number">Number within the kind.</param>
/// <param name="CustomName">Name of an "other" section.</param>
/// <param name="Text">The lines of the section, without its heading.</param>
/// <param name="Offset">Where the section starts in the text (its heading, or its first line when it has none).</param>
/// <param name="TextOffset">Where the lines of the section start (after the heading).</param>
public sealed record LyricsSection(SectionKind Kind, int Number, string? CustomName, string Text, int Offset, int TextOffset)
{
    /// <summary>The label of the section (V1, R, ...).</summary>
    public string Label => SongSection.LabelFor(Kind, Number, CustomName);
}

/// <summary>The result of reading a lyrics text.</summary>
/// <param name="Sections">The sections, each once, in the order they first appear.</param>
/// <param name="Order">The labels in the order of the text, repeats included.</param>
/// <param name="HasRepeats">True when the text names or repeats a section more than once.</param>
public sealed record ParsedLyrics(IReadOnlyList<LyricsSection> Sections, IReadOnlyList<string> Order, bool HasRepeats);

/// <summary>
/// The whole lyrics of a song as one text, the way the Edit workspace shows them: sections separated by a blank line, each
/// with an optional heading line ("Verse 1", "Chorus", "[Tag]"). Headings are written in the language of the interface and read
/// in every language of the interface, so that a song pasted from elsewhere falls into the right sections.
/// </summary>
public static class SongLyrics
{
    private static readonly string[] Languages = [.. UiLanguages.All.Select(l => l.Code)];

    private static readonly (SectionKind Kind, string ResourceKey, string[] Synonyms, string Short)[] Kinds =
    [
        (SectionKind.Verse, "Section.Verse", ["verse", "vers", "couplet", "strophe", "stanza"], "v"),
        (SectionKind.Chorus, "Section.Chorus", ["chorus", "refrain", "refrein", "kehrvers"], "r"),
        (SectionKind.Bridge, "Section.Bridge", ["bridge", "brug", "brücke", "bruecke", "pont"], "b"),
        (SectionKind.PreChorus, "Section.PreChorus", ["pre-chorus", "prechorus", "pre chorus", "pre-refrein", "voorrefrein", "pré-refrain", "pre-refrain", "vorrefrain"], "pc"),
        (SectionKind.Ending, "Section.Ending", ["ending", "end", "outro", "slot", "einde", "schluss", "ende", "final", "fin", "coda"], "e"),
        (SectionKind.Intro, "Section.Intro", ["intro", "inleiding", "einleitung", "introduction"], "i"),
    ];

    private static readonly Lazy<Dictionary<string, SectionKind>> Names = new(BuildNames);

    private static readonly Lazy<HashSet<string>> OtherNames = new(() =>
        new HashSet<string>(Languages.Select(l => Loc.Get("Section.Other", l)), StringComparer.OrdinalIgnoreCase));

    private static Dictionary<string, SectionKind> BuildNames()
    {
        var names = new Dictionary<string, SectionKind>(StringComparer.OrdinalIgnoreCase);
        foreach ((SectionKind kind, string key, string[] synonyms, _) in Kinds)
        {
            foreach (string name in Languages.Select(l => Loc.Get(key, l)).Concat(synonyms))
            {
                names.TryAdd(name, kind);
            }
        }

        return names;
    }

    /// <summary>The full name of a section in the language of the interface: "Verse 1", "Chorus", "Chorus 2", or the custom name.</summary>
    public static string FullName(SectionKind kind, int number, string? customName)
    {
        if (kind == SectionKind.Other)
        {
            return string.IsNullOrWhiteSpace(customName) ? WithNumber(Loc.Get("Section.Other"), number, always: false) : customName.Trim();
        }

        string key = Kinds.First(k => k.Kind == kind).ResourceKey;
        return WithNumber(Loc.Get(key), number, always: kind == SectionKind.Verse);
    }

    /// <summary>The heading line that starts a section in the lyrics text.</summary>
    public static string Heading(SectionKind kind, int number, string? customName) =>
        kind == SectionKind.Other ? "[" + FullName(kind, number, customName) + "]" : FullName(kind, number, customName);

    private static string WithNumber(string name, int number, bool always) =>
        always || number > 1 ? name + " " + Math.Max(1, number).ToString(CultureInfo.InvariantCulture) : name;

    /// <summary>Writes sections as one text. Empty lines inside a section are left out: a blank line is what separates sections.</summary>
    /// <param name="sections">The sections in order.</param>
    /// <param name="offsets">Receives, per section, where its heading starts in the text.</param>
    public static string Format(IEnumerable<(SectionKind Kind, int Number, string? CustomName, string Text)> sections, out IReadOnlyList<int> offsets)
    {
        var text = new StringBuilder();
        var starts = new List<int>();
        foreach ((SectionKind kind, int number, string? customName, string body) in sections)
        {
            if (text.Length > 0)
            {
                text.Append('\n');
            }

            starts.Add(text.Length);
            text.Append(Heading(kind, number, customName)).Append('\n');
            foreach (string line in Lines(body))
            {
                text.Append(line).Append('\n');
            }
        }

        offsets = starts;
        return text.ToString();
    }

    /// <summary>The non-empty lines of a section text, without trailing spaces.</summary>
    public static IEnumerable<string> Lines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0);

    /// <summary>
    /// Reads a lyrics text. A heading line starts a section; so does the first line after a blank line (a verse with the next
    /// number). A section that appears again (the same heading without text, or the same text) is not a new section: it is
    /// a repeat, reported in <see cref="ParsedLyrics.Order"/>.
    /// </summary>
    public static ParsedLyrics Parse(string? text)
    {
        string source = (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var sections = new List<LyricsSection>();
        var order = new List<string>();
        bool repeats = false;

        Block? current = null;
        bool broken = false;

        void Flush()
        {
            if (current is null)
            {
                return;
            }

            repeats |= Place(current, sections, order, source.Length);
            current = null;
        }

        int offset = 0;
        foreach (string raw in source.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0)
            {
                broken = current is { Lines.Count: > 0 };
            }
            else if (TryHeading(line, out SectionKind kind, out int? number, out string? custom))
            {
                Flush();
                current = new Block(kind, number, custom, Explicit: true, offset, offset + raw.Length + 1);
                broken = false;
            }
            else
            {
                if (current is null || broken)
                {
                    Flush();
                    current = new Block(SectionKind.Verse, null, null, Explicit: false, offset, offset);
                    broken = false;
                }

                current.Lines.Add(raw.TrimEnd());
            }

            offset += raw.Length + 1;
        }

        Flush();
        return new ParsedLyrics(sections, order, repeats);
    }

    /// <summary>Adds a block as a new section, or records it as a repeat of an existing one. Returns true for a repeat.</summary>
    private static bool Place(Block block, List<LyricsSection> sections, List<string> order, int textLength)
    {
        string body = string.Join('\n', block.Lines);
        LyricsSection? Same(Func<LyricsSection, bool> match) => sections.FirstOrDefault(match);
        LyricsSection? repeat;
        int number;
        if (!block.Explicit)
        {
            // Text without a heading: the same text as an earlier section is that section again, anything else is the next verse.
            repeat = Same(s => s.Text == body);
            number = NextNumber(sections, SectionKind.Verse);
        }
        else if (block.Number is { } given)
        {
            string label = SongSection.LabelFor(block.Kind, given, block.CustomName);
            repeat = Same(s => string.Equals(s.Label, label, StringComparison.OrdinalIgnoreCase) && (body.Length == 0 || s.Text == body));
            number = given;
        }
        else if (block.Kind == SectionKind.Verse)
        {
            repeat = body.Length == 0 ? null : Same(s => s.Kind == SectionKind.Verse && s.Text == body);
            number = NextNumber(sections, SectionKind.Verse);
        }
        else
        {
            bool SameKind(LyricsSection s) => s.Kind == block.Kind
                && string.Equals(s.CustomName ?? string.Empty, block.CustomName ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            // "Chorus" again without text is the chorus again; with the same text too; with other text it is the next chorus.
            repeat = body.Length == 0 ? Same(SameKind) : Same(s => SameKind(s) && s.Text == body);
            number = sections.Any(SameKind) ? sections.Where(SameKind).Max(s => s.Number) + 1 : 1;
        }

        if (repeat is not null)
        {
            order.Add(repeat.Label);
            return true;
        }

        var section = new LyricsSection(block.Kind, Math.Max(1, number), block.CustomName, body, block.Offset, Math.Min(block.TextOffset, textLength));
        sections.Add(section);
        order.Add(section.Label);
        return false;
    }

    private static int NextNumber(List<LyricsSection> sections, SectionKind kind) =>
        sections.Where(s => s.Kind == kind).Select(s => s.Number).DefaultIfEmpty(0).Max() + 1;

    /// <summary>
    /// True when a line is a heading: a section name in any language of the interface with an optional number ("Verse 2",
    /// "Refrein:", "(Chorus)"), a short label with a number ("V2"), a bare number ("2."), or anything in square brackets.
    /// </summary>
    public static bool TryHeading(string line, out SectionKind kind, out int? number, out string? customName)
    {
        kind = SectionKind.Verse;
        number = null;
        customName = null;
        string text = line.Trim();
        bool square = text.Length > 2 && text[0] == '[' && text[^1] == ']';
        bool round = text.Length > 2 && text[0] == '(' && text[^1] == ')';
        if (square || round)
        {
            text = text[1..^1].Trim();
        }
        else
        {
            text = text.TrimEnd(':').TrimEnd();
            if (text.Length > 1 && text[^1] == '.' && text.AsSpan(0, text.Length - 1).IndexOfAnyExceptInRange('0', '9') < 0)
            {
                // "2." on a line of its own.
                text = text[..^1];
            }
        }

        if (text.Length == 0 || text.Length > 40)
        {
            return false;
        }

        // Split a trailing number of one or two digits from the name.
        int digits = 0;
        while (digits < text.Length && char.IsAsciiDigit(text[^(digits + 1)]))
        {
            digits++;
        }

        string name = text[..^digits].Trim();
        if (digits is 1 or 2)
        {
            number = int.Parse(text[^digits..], CultureInfo.InvariantCulture);
        }
        else if (digits > 2)
        {
            name = text;
        }

        if (name.Length == 0)
        {
            // "2" or "2." on a line of its own: verse 2.
            return number is > 0 && !round;
        }

        if (Names.Value.TryGetValue(name, out kind))
        {
            return number is null or > 0;
        }

        foreach ((SectionKind k, _, _, string shortLabel) in Kinds)
        {
            if (string.Equals(name, shortLabel, StringComparison.OrdinalIgnoreCase) && (number is > 0 || (square && number is null)))
            {
                kind = k;
                return true;
            }
        }

        if (square)
        {
            kind = SectionKind.Other;
            if (OtherNames.Value.Contains(name))
            {
                return true;
            }

            // Any other name in square brackets is a section of its own with that name.
            number = null;
            customName = text;
            return true;
        }

        kind = SectionKind.Verse;
        number = null;
        return false;
    }

    private sealed record Block(SectionKind Kind, int? Number, string? CustomName, bool Explicit, int Offset, int TextOffset)
    {
        public List<string> Lines { get; } = [];
    }
}
