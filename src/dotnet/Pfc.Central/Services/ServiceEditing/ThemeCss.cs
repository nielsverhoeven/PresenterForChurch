// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text.RegularExpressions;
using Pfc.Domain;

namespace Pfc.Central.Services;

/// <summary>
/// The parts of a theme that go into a <c>style</c> attribute. Nothing of a theme is written there as it is: colours must match
/// #RRGGBB or #AARRGGBB and the background picture must be a blob hash.
/// </summary>
public static partial class ThemeCss
{
    /// <summary>#RRGGBB or #AARRGGBB as <c>rgba()</c>; null for anything else.</summary>
    public static string? Color(string? value)
    {
        if (value is null || !ColorRegex().IsMatch(value))
        {
            return null;
        }

        int offset = value.Length == 9 ? 2 : 0;
        int alpha = offset == 0 ? 255 : Hex(value, 1);
        return string.Create(CultureInfo.InvariantCulture,
            $"rgba({Hex(value, 1 + offset)},{Hex(value, 3 + offset)},{Hex(value, 5 + offset)},{alpha / 255.0:0.###})");
    }

    /// <summary>The style of a preview tile.</summary>
    public static string Preview(Theme theme, string? backgroundHash)
    {
        ArgumentNullException.ThrowIfNull(theme);
        string style = $"background-color:{Color(theme.BackgroundColor) ?? "rgba(0,0,0,1)"};color:{Color(theme.Text.Color) ?? "rgba(255,255,255,1)"};";
        if (BlobStore.IsHash(backgroundHash))
        {
            style += $"background-image:url('/files/{backgroundHash}');";
        }

        string align = theme.Text.Alignment switch { TextAlignment.Left => "left", TextAlignment.Right => "right", _ => "center" };
        string place = theme.VerticalAlignment switch { VerticalAlignment.Top => "flex-start", VerticalAlignment.Bottom => "flex-end", _ => "center" };
        return style + $"text-align:{align};justify-content:{place};font-weight:{(theme.Text.Bold ? "700" : "400")};"
            + $"font-style:{(theme.Text.Italic ? "italic" : "normal")};";
    }

    private static int Hex(string value, int at) => int.Parse(value.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"\A#(?:[0-9a-fA-F]{6}|[0-9a-fA-F]{8})\z")]
    private static partial Regex ColorRegex();
}
