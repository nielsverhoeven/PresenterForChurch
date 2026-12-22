// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text.RegularExpressions;

namespace Pfc.Central.Editing;

/// <summary>Turns theme values into CSS. Nothing reaches a style attribute without passing through here.</summary>
public static partial class CssGuard
{
    /// <summary>True for #RGB, #RRGGBB and #AARRGGBB (the order of a theme: alpha first).</summary>
    public static bool IsColor(string? value) => value is not null && ColorRegex().IsMatch(value);

    /// <summary>The CSS form of a theme colour; <paramref name="fallback"/> (a constant of the caller) when it is not one.</summary>
    public static string Color(string? value, string fallback = "#000000")
    {
        if (!IsColor(value))
        {
            return fallback;
        }

        if (value!.Length != 9)
        {
            return value;
        }

        int alpha = Hex(value, 1);
        return string.Create(CultureInfo.InvariantCulture, $"rgba({Hex(value, 3)},{Hex(value, 5)},{Hex(value, 7)},{Math.Round(alpha / 255.0, 3)})");
    }

    /// <summary>#RRGGBB for a colour input, without alpha.</summary>
    public static string Opaque(string? value) => !IsColor(value)
        ? "#000000"
        : value!.Length switch
        {
            4 => string.Concat("#", new string(value[1], 2), new string(value[2], 2), new string(value[3], 2)),
            9 => "#" + value[3..],
            _ => value,
        };

    /// <summary>The colour of a colour input, keeping the alpha of the current value.</summary>
    public static string WithRgb(string? current, string rgb) =>
        IsColor(current) && current!.Length == 9 && IsColor(rgb) && rgb.Length == 7 ? current[..3] + rgb[1..] : rgb;

    /// <summary>Letters, digits, spaces, hyphens, underscores and full stops; at most 60 characters.</summary>
    public static bool IsFontFamily(string? value) => value is not null && FontRegex().IsMatch(value) && !string.IsNullOrWhiteSpace(value);

    /// <summary>A quoted font list; only the generic fallback when the name is not safe.</summary>
    public static string FontList(string? family) =>
        IsFontFamily(family) ? $"'{family}', system-ui, sans-serif" : "system-ui, sans-serif";

    /// <summary>A length on the 1920 pixel wide reference canvas as a part of the width of the preview.</summary>
    public static string Canvas(double pixels) =>
        string.Create(CultureInfo.InvariantCulture, $"{Math.Round((double.IsFinite(pixels) ? Math.Clamp(pixels, -1920, 1920) : 0) / 19.2, 4)}cqw");

    private static int Hex(string value, int at) => int.Parse(value.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"\A#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})\z")]
    private static partial Regex ColorRegex();

    [GeneratedRegex(@"\A[\p{L}\p{Nd} _.\-]{1,60}\z")]
    private static partial Regex FontRegex();
}
