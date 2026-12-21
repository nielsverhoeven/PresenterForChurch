// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace Pfc.Desktop.Controls;

/// <summary>
/// Access from code to the design tokens of <c>Styles/Tokens.axaml</c>. Controls that draw themselves take their colours from
/// here, so that no colour of the interface is written in a view or a control.
/// </summary>
public static class Tokens
{
    /// <summary>The brush of a token (for example <c>"LiveRed"</c>); transparent when the application has no such token.</summary>
    public static IBrush Brush(string token)
    {
        if (Application.Current is { } app && app.TryGetResource(token + "Brush", ThemeVariant.Dark, out object? value) && value is IBrush brush)
        {
            return brush;
        }

        return Brushes.Transparent;
    }

    /// <summary>The colour of a token; transparent when the application has no such token.</summary>
    public static Color Color(string token) =>
        Application.Current is { } app && app.TryGetResource(token, ThemeVariant.Dark, out object? value) && value is Color color
            ? color
            : Colors.Transparent;

    /// <summary>Any application resource by key (icons, measures).</summary>
    public static object? Resource(string key) =>
        Application.Current is { } app && app.TryGetResource(key, ThemeVariant.Dark, out object? value) ? value : null;
}
