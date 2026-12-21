// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Data.Converters;
using Avalonia.Media;
using Pfc.Desktop.Services;

namespace Pfc.Desktop.Controls;

/// <summary>
/// The brushes of a song section: the operator's own colour from the preferences when there is one, otherwise the design
/// token. Text on a section colour is white; on an own colour that is too light for white it becomes dark.
/// </summary>
public static class SectionBrushes
{
    /// <summary>White text must reach this contrast on the fill; below it the dark text is used.</summary>
    private const double MinimumContrastOfWhite = 4.5;

    /// <summary>Converter for XAML: values are the colour group and the stored own colours; the result is the fill.</summary>
    public static IMultiValueConverter FillConverter { get; } =
        new FuncMultiValueConverter<object?, IBrush>(values => Pick(values, text: false));

    /// <summary>Converter for XAML: values are the colour group and the stored own colours; the result is the text colour on the fill.</summary>
    public static IMultiValueConverter TextConverter { get; } =
        new FuncMultiValueConverter<object?, IBrush>(values => Pick(values, text: true));

    /// <summary>The fill of a colour group.</summary>
    public static IBrush Fill(SectionColorKind kind, string? overrides) =>
        Own(kind, overrides) is { } own ? new SolidColorBrush(own) : Tokens.Brush(SectionColors.TokenOf(kind));

    /// <summary>The text colour on the fill of a colour group.</summary>
    public static IBrush TextOn(SectionColorKind kind, string? overrides) =>
        Own(kind, overrides) is { } own && ContrastOfWhite(own) < MinimumContrastOfWhite ? Tokens.Brush("Ink") : Tokens.Brush("TextOnColor");

    private static IBrush Pick(IEnumerable<object?> values, bool text)
    {
        SectionColorKind kind = SectionColorKind.Other;
        string? overrides = null;
        foreach (object? value in values)
        {
            if (value is SectionColorKind k)
            {
                kind = k;
            }
            else if (value is string s)
            {
                overrides = s;
            }
        }

        return text ? TextOn(kind, overrides) : Fill(kind, overrides);
    }

    private static Color? Own(SectionColorKind kind, string? overrides) =>
        SectionColors.OverrideOf(overrides, kind) is { } hex && Color.TryParse(hex, out Color colour) ? colour : null;

    private static double ContrastOfWhite(Color c)
    {
        static double Channel(byte v)
        {
            double x = v / 255.0;
            return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        }

        double luminance = (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));
        return 1.05 / (luminance + 0.05);
    }
}
