// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;

namespace Pfc.Central.Services;

/// <summary>
/// Search form of text: lower case, diacritics removed, only letters, digits and single spaces. It uses its own table because
/// <see cref="string.Normalize()"/> does nothing under invariant globalization.
/// </summary>
internal static class TextFolding
{
    // Each group: the plain letter(s), then the accented forms that fold to it.
    private static readonly string[] Groups =
    [
        "a:àáâãäåāăąǎ", "c:çćĉċč", "d:ďđð", "e:èéêëēĕėęě", "g:ĝğġģ", "h:ĥħ", "i:ìíîïĩīĭįıǐ", "j:ĵ", "k:ķ", "l:ĺļľŀł",
        "n:ñńņňŉ", "o:òóôõöøōŏőǒ", "r:ŕŗř", "s:śŝşšș", "t:ţťŧț", "u:ùúûüũūŭůűųǔ", "w:ŵ", "y:ýÿŷ", "z:źżž",
        "ae:æ", "oe:œ", "ss:ß", "th:þ",
    ];

    private static readonly Dictionary<char, string> Map = Groups
        .Select(g => g.Split(':'))
        .SelectMany(p => p[1].Select(c => (Accented: c, Plain: p[0])))
        .ToDictionary(x => x.Accented, x => x.Plain);

    public static string Fold(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var result = new StringBuilder(text.Length);
        bool space = false;
        foreach (char original in text)
        {
            char c = char.ToLowerInvariant(original);
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark || c is '\'' or '’')
            {
                continue;
            }

            if (!char.IsLetterOrDigit(c))
            {
                space = result.Length > 0;
                continue;
            }

            if (space)
            {
                result.Append(' ');
                space = false;
            }

            if (Map.TryGetValue(c, out string? plain))
            {
                result.Append(plain);
            }
            else
            {
                result.Append(c);
            }
        }

        return result.ToString();
    }
}
