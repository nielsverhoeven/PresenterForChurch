// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;

namespace Pfc.Contracts;

/// <summary>
/// Cleans a device name before it is shown to an operator. A name comes from a stranger on the network, so it must not be able
/// to disguise itself: control, bidirectional and other invisible format characters are removed, whitespace is collapsed and the
/// length is limited. The phone applies the same function before it sends its name, so both ends hash the same text.
/// </summary>
public static class DeviceNames
{
    /// <summary>Longest cleaned name, in text elements.</summary>
    public const int MaxLength = 40;

    /// <summary>The name used when nothing printable is left.</summary>
    public const string Fallback = "Unknown device";

    /// <summary>Returns the cleaned name (never null or empty).</summary>
    public static string Sanitize(string? name, string fallback = Fallback)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return fallback;
        }

        var sb = new StringBuilder(name.Length);
        bool space = false;
        foreach (char c in name)
        {
            UnicodeCategory category = char.GetUnicodeCategory(c);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)
            {
                continue;
            }

            if (char.IsWhiteSpace(c) || category == UnicodeCategory.SpaceSeparator)
            {
                space = sb.Length > 0;
                continue;
            }

            if (space)
            {
                sb.Append(' ');
                space = false;
            }

            sb.Append(c);
        }

        string cleaned = sb.ToString();
        if (cleaned.Length > 0 && StringInfo.ParseCombiningCharacters(cleaned).Length > MaxLength)
        {
            int[] starts = StringInfo.ParseCombiningCharacters(cleaned);
            cleaned = cleaned[..starts[MaxLength]].TrimEnd();
        }

        // Unpaired surrogates would not survive UTF-8; drop what is left of them.
        cleaned = string.Concat(cleaned.Where((ch, i) => !char.IsSurrogate(ch)
            || (char.IsHighSurrogate(ch) && i + 1 < cleaned.Length && char.IsLowSurrogate(cleaned[i + 1]))
            || (char.IsLowSurrogate(ch) && i > 0 && char.IsHighSurrogate(cleaned[i - 1]))));
        return cleaned.Length == 0 ? fallback : cleaned;
    }
}
