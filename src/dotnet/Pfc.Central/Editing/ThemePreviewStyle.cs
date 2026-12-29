// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using Pfc.Central.Contracts;
using Pfc.Domain;

namespace Pfc.Central.Editing;

/// <summary>The style attributes of a preview of a theme. Every value passes <see cref="CssGuard"/>.</summary>
public static class ThemePreviewStyle
{
    public static string Slide(ThemePayload payload, string? backgroundHash)
    {
        ArgumentNullException.ThrowIfNull(payload);
        Theme theme = payload.Theme;
        var css = new StringBuilder("background-color:").Append(CssGuard.Color(theme.BackgroundColor)).Append(';');
        if (File(backgroundHash) is { } file)
        {
            css.Append("background-image:url('").Append(file).Append("');");
        }

        return css.ToString();
    }

    /// <summary>The address of a file of the library, or null when this is no hash.</summary>
    public static string? File(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitLower) ? "/files/" + hash : null;

    /// <summary>The place and size of a block, for what is drawn over the slide.</summary>
    public static string Place(ThemeBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        return $"left:{CssGuard.Canvas(block.X)};top:{CssGuard.Canvas(block.Y)};width:{CssGuard.Canvas(block.Width)};height:{CssGuard.Canvas(block.Height)};";
    }

    /// <summary>How a picture fills its block.</summary>
    public static string Fit(PictureFit fit) => "object-fit:" + fit switch
    {
        PictureFit.Cover => "cover",
        PictureFit.Stretch => "fill",
        _ => "contain",
    };

    /// <summary>One block.</summary>
    public static string Block(ThemeBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        if (block.Content == ThemeBlockContent.Picture)
        {
            // Pictures fill their block; the padding is for text.
            block = block with { Padding = 0 };
        }

        string justify = block.VerticalAlignment switch
        {
            VerticalAlignment.Top => "flex-start",
            VerticalAlignment.Bottom => "flex-end",
            _ => "center",
        };
        var css = new StringBuilder(Place(block));
        css.Append(CultureInfo.InvariantCulture, $"justify-content:{justify};padding:{CssGuard.Canvas(Math.Max(0, block.Padding))};border-radius:{CssGuard.Canvas(Math.Max(0, block.CornerRadius))};");
        css.Append(CultureInfo.InvariantCulture, $"opacity:{Math.Clamp(block.Opacity, 0, 1):0.###};line-height:{Math.Clamp(block.LineSpacing, 0.5, 4):0.###};");
        if (block.FillColor is not null)
        {
            css.Append("background-color:").Append(CssGuard.Color(block.FillColor)).Append(';');
        }

        if (block.BorderWidth > 0)
        {
            // Inside the edge and behind the content, without taking room: like the engine draws it.
            css.Append("box-shadow:inset 0 0 0 ").Append(CssGuard.Canvas(block.BorderWidth)).Append(' ').Append(CssGuard.Color(block.BorderColor, "#FFFFFF")).Append(';');
        }

        return block.Style is { } style ? css.Append(Text(style)).ToString() : css.ToString();
    }

    public static string Text(TextStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);
        string align = style.Alignment switch
        {
            TextAlignment.Left => "left",
            TextAlignment.Right => "right",
            _ => "center",
        };
        var css = new StringBuilder(string.Create(CultureInfo.InvariantCulture,
            $"font-family:{CssGuard.FontList(style.FontFamily)};font-size:{CssGuard.Canvas(style.FontSize)};color:{CssGuard.Color(style.Color, "#FFFFFF")};text-align:{align};"));
        css.Append(style.Bold ? "font-weight:700;" : "font-weight:400;").Append(style.Italic ? "font-style:italic;" : "font-style:normal;");
        if (style.Shadow is { } s)
        {
            css.Append("text-shadow:").Append(CssGuard.Canvas(s.OffsetX)).Append(' ').Append(CssGuard.Canvas(s.OffsetY)).Append(' ')
                .Append(CssGuard.Canvas(Math.Max(0, s.Blur))).Append(' ').Append(CssGuard.Color(s.Color)).Append(';');
        }

        if (style.Outline is { Width: > 0 } o)
        {
            // Twice the width, painted behind the letters: what stays visible outside them is the width.
            css.Append("-webkit-text-stroke:").Append(CssGuard.Canvas(o.Width * 2)).Append(' ').Append(CssGuard.Color(o.Color))
                .Append(";paint-order:stroke fill;");
        }

        return css.ToString();
    }
}
