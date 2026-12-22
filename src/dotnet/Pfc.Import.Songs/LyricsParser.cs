// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text.RegularExpressions;
using Pfc.Domain;

namespace Pfc.Import;

/// <summary>Result of parsing lyrics text into sections.</summary>
/// <param name="Sections">Distinct sections in order of first appearance.</param>
/// <param name="Order">Section labels in the order they appear in the text (repeats included).</param>
/// <param name="LabelledBlocks">Blocks that had an explicit label.</param>
/// <param name="UnlabelledBlocks">Blocks without a label (became verses).</param>
/// <param name="RepeatsMerged">Blocks identical to an earlier section that were turned into a repeat.</param>
public sealed record ParsedLyrics(IReadOnlyList<SongSection> Sections, IReadOnlyList<string> Order, int LabelledBlocks, int UnlabelledBlocks, int RepeatsMerged)
{
    /// <summary>True when the text order differs from the sections in order (some section is repeated or moved).</summary>
    public bool HasCustomOrder => !Order.SequenceEqual(Sections.Select(s => s.Label));
}

/// <summary>Splits plain lyrics text into sections, recognising English and Dutch section labels.</summary>
public static partial class LyricsParser
{
    private static readonly Regex LabelRegex = BuildLabelRegex();

    /// <summary>Tries to read a line as a section label.</summary>
    public static bool TryParseLabel(string line, out SectionKind kind, out int? number, out string? customName)
    {
        kind = SectionKind.Verse;
        number = null;
        customName = null;
        // A label is a short line; longer lines are text (and would make the pattern backtrack for a long time).
        string candidate = line.Trim();
        if (candidate.Length > 48)
        {
            return false;
        }

        Match m = LabelRegex.Match(candidate);
        if (!m.Success)
        {
            return false;
        }

        string word = m.Groups["word"].Value.ToLowerInvariant().Replace(" ", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        switch (word)
        {
            case "verse":
            case "vers":
            case "couplet":
                kind = SectionKind.Verse;
                break;
            case "chorus":
            case "refrein":
                kind = SectionKind.Chorus;
                break;
            case "bridge":
            case "brug":
                kind = SectionKind.Bridge;
                break;
            case "prechorus":
            case "voorrefrein":
                kind = SectionKind.PreChorus;
                break;
            case "ending":
            case "slot":
            case "outro":
            case "coda":
                kind = SectionKind.Ending;
                break;
            case "intro":
                kind = SectionKind.Intro;
                break;
            default:
                kind = SectionKind.Other;
                customName = "Tag";
                break;
        }

        if (m.Groups["num"].Success && int.TryParse(m.Groups["num"].ValueSpan, out int n) && n > 0)
        {
            number = n;
        }

        return true;
    }

    /// <summary>Parses plain text (blank lines separate sections; label lines name the following block).</summary>
    /// <remarks>
    /// Texts from presentation software often have a blank line where a long verse went on on the next slide. So when the
    /// text labels its verses, a block without a label belongs to the labelled section before it, and the section is stored
    /// whole. When no verse has a label (only the chorus is named, or nothing), a block without a label is a verse of its own.
    /// </remarks>
    public static ParsedLyrics Parse(string text)
    {
        var sections = new List<SongSection>();
        var order = new List<string>();
        var current = new List<string>();
        (SectionKind Kind, int? Number, string? Custom)? pending = null;
        int labelled = 0;
        int unlabelled = 0;
        int merged = 0;
        int maxVerse = 0;

        string[] rows = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        bool versesAreLabelled = rows.Any(r => TryParseLabel(r, out SectionKind k, out _, out _) && k == SectionKind.Verse);

        void Finish()
        {
            if (current.Count == 0)
            {
                return;
            }

            string[] lines = current.ToArray();
            current.Clear();
            SectionKind kind = pending?.Kind ?? SectionKind.Verse;
            int? requested = pending?.Number;
            string? custom = pending?.Custom;
            bool wasLabelled = pending is not null;
            pending = null;
            if (wasLabelled)
            {
                labelled++;
            }
            else
            {
                unlabelled++;
            }

            SongSection? sameText = sections.FirstOrDefault(s => s.Lines.SequenceEqual(lines) && (!wasLabelled || s.Kind == kind));
            if (sameText is not null)
            {
                order.Add(sameText.Label);
                merged++;
                return;
            }

            // The label of a section with a name of its own is that name, so a second, different one gets its number in the name.
            string? Name(int n) => custom is not null && n > 1 ? custom + n.ToString(CultureInfo.InvariantCulture) : custom;
            int number = requested ?? (kind == SectionKind.Verse ? maxVerse + 1 : 1);
            while (sections.Any(s => s.Label == SongSection.LabelFor(kind, number, Name(number))))
            {
                number++;
            }

            if (kind == SectionKind.Verse)
            {
                maxVerse = Math.Max(maxVerse, number);
            }

            var section = new SongSection(kind, number, lines, Name(number));
            sections.Add(section);
            order.Add(section.Label);
        }

        foreach (string raw in rows)
        {
            string line = raw.Trim();
            if (line.Length == 0)
            {
                if (!(versesAreLabelled && pending is not null))
                {
                    Finish();
                }
            }
            else if (TryParseLabel(line, out SectionKind k, out int? n, out string? custom))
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
        return new ParsedLyrics(sections, order, labelled, unlabelled, merged);
    }

    private static Regex BuildLabelRegex() => new(
        @"^[\[\(]?\s*(?<word>verse|vers|couplet|chorus|refrein|bridge|brug|pre[\s\-]?chorus|voorrefrein|ending|slot|outro|coda|intro|tag)\s*(?<num>\d{1,2})?\s*[:.\-]?\s*[\]\)]?\s*(?:\([^)]*\))?\s*(?:x\d+|\d+x)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
