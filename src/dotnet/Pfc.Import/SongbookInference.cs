// SPDX-License-Identifier: GPL-3.0-only
using System.Text.RegularExpressions;

namespace Pfc.Import;

/// <summary>A songbook candidate read from a title.</summary>
public sealed record SongbookCandidate(string Word, string Canonical, int Number, bool Known);

/// <summary>Conservative detection of songbook + number in titles such as "Psalm 42".</summary>
public static partial class SongbookInference
{
    private static readonly Dictionary<string, string> KnownBooks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["psalm"] = "Psalm",
        ["psalmen"] = "Psalm",
        ["ps"] = "Psalm",
        ["gezang"] = "Gezang",
        ["gezangen"] = "Gezang",
        ["gz"] = "Gezang",
        ["lied"] = "Lied",
        ["liedboek"] = "Liedboek",
        ["hymn"] = "Hymn",
        ["song"] = "Song",
        ["zang"] = "Zang",
        ["opwekking"] = "Opwekking",
    };

    /// <summary>Minimum number of titles that must share an unknown book word before it is accepted.</summary>
    public const int MinimumUnknownCount = 3;

    /// <summary>Reads "Word 123" from a title. Known songbook words may be followed by a separator and more text.</summary>
    public static SongbookCandidate? Extract(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        Match m = Pattern().Match(title.Trim());
        if (!m.Success || !int.TryParse(m.Groups["num"].ValueSpan, out int number) || number <= 0)
        {
            return null;
        }

        string word = m.Groups["book"].Value.TrimEnd('.');
        bool known = KnownBooks.TryGetValue(word, out string? canonical);
        bool hasRest = m.Groups["rest"].Success;
        if (!known && hasRest)
        {
            return null;
        }

        canonical ??= char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant();
        return new SongbookCandidate(word.ToLowerInvariant(), canonical, number, known);
    }

    [GeneratedRegex(@"^(?<book>\p{L}[\p{L}']{0,24}\.?)\s*(?<num>\d{1,4})(?:\s*[-–—:.]\s*(?<rest>\S.*))?$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
