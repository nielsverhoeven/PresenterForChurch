// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;

namespace Pfc.Desktop.Services;

/// <summary>The six colour groups of song sections. Intro and ending share one colour; every verse has the same one.</summary>
public enum SectionColorKind
{
    /// <summary>Verse.</summary>
    Verse,

    /// <summary>Chorus.</summary>
    Chorus,

    /// <summary>Bridge.</summary>
    Bridge,

    /// <summary>Pre-chorus.</summary>
    PreChorus,

    /// <summary>Intro and ending.</summary>
    IntroEnding,

    /// <summary>Everything else.</summary>
    Other,
}

/// <summary>
/// The colour of a song section: the operator's own colour from the preferences, otherwise the design token
/// (<c>SectionVerse</c>, <c>SectionChorus</c>, ... in <c>Styles/Tokens.axaml</c>). Pure text handling, so that it can be
/// used and tested without a running application; turn the result into a brush with <c>Controls.Tokens</c>.
/// </summary>
public static class SectionColors
{
    private static readonly System.Buffers.SearchValues<char> HexDigits = System.Buffers.SearchValues.Create("0123456789abcdefABCDEF");

    /// <summary>All colour groups, in the order of the design.</summary>
    public static IReadOnlyList<SectionColorKind> Kinds { get; } =
        [SectionColorKind.Verse, SectionColorKind.Chorus, SectionColorKind.Bridge, SectionColorKind.PreChorus, SectionColorKind.IntroEnding, SectionColorKind.Other];

    /// <summary>The colour group of a section kind.</summary>
    public static SectionColorKind KindOf(SectionKind kind) => kind switch
    {
        SectionKind.Verse => SectionColorKind.Verse,
        SectionKind.Chorus => SectionColorKind.Chorus,
        SectionKind.Bridge => SectionColorKind.Bridge,
        SectionKind.PreChorus => SectionColorKind.PreChorus,
        SectionKind.Intro or SectionKind.Ending => SectionColorKind.IntroEnding,
        _ => SectionColorKind.Other,
    };

    /// <summary>The name of the design token of a colour group (add <c>Brush</c> for the brush).</summary>
    public static string TokenOf(SectionColorKind kind) => "Section" + kind;

    /// <summary>The operator's own colour (<c>#RRGGBB</c>) of a group, or null when the token applies.</summary>
    public static string? OverrideOf(string? overrides, SectionColorKind kind) =>
        Parse(overrides).TryGetValue(kind, out string? value) ? value : null;

    /// <summary>The stored text with one group set to <paramref name="colour"/> (<c>#RRGGBB</c>), or back to the token when it is null or not a colour.</summary>
    public static string WithOverride(string? overrides, SectionColorKind kind, string? colour)
    {
        Dictionary<SectionColorKind, string> map = Parse(overrides);
        if (Normalize(colour) is { } value)
        {
            map[kind] = value;
        }
        else
        {
            map.Remove(kind);
        }

        return string.Join(';', Kinds.Where(map.ContainsKey).Select(k => k + "=" + map[k]));
    }

    private static Dictionary<SectionColorKind, string> Parse(string? overrides)
    {
        var map = new Dictionary<SectionColorKind, string>();
        foreach (string pair in (overrides ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = pair.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0 && Enum.TryParse(pair[..eq], ignoreCase: false, out SectionColorKind kind) && Enum.IsDefined(kind) && Normalize(pair[(eq + 1)..]) is { } value)
            {
                map[kind] = value;
            }
        }

        return map;
    }

    private static string? Normalize(string? colour)
    {
        string text = (colour ?? string.Empty).Trim();
        return text.Length == 7 && text[0] == '#' && text.AsSpan(1).IndexOfAnyExcept(HexDigits) < 0
            ? text.ToUpperInvariant()
            : null;
    }
}
