// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Pfc.Domain;
using DomainAlign = Pfc.Domain.TextAlignment;
using DomainVAlign = Pfc.Domain.VerticalAlignment;

namespace Pfc.Desktop.Controls;

/// <summary>Draws the background and the blocks of a theme the way the engine does, for the thumbnails and the theme editor.</summary>
internal static class SlidePainter
{
    /// <summary>The engine never makes text smaller than this part of its size.</summary>
    private const double MinimumShrink = 0.25;

    /// <summary>Below this width a drawing leaves out shadows and outlines.</summary>
    private const double EffectsWidth = 140;

    /// <summary>The background: the colour and the picture of the theme.</summary>
    public static void DrawBackground(DrawingContext context, Rect canvas, Theme theme, Action redraw)
    {
        context.DrawRectangle(new SolidColorBrush(ParseColor(theme.BackgroundColor, Tokens.Color("Ink"))), null, canvas);
        if (SlideImages.Get(theme.BackgroundImagePath, redraw) is { } image)
        {
            DrawPicture(context, image, canvas, PictureFit.Cover);
        }
    }

    /// <summary>The blocks of a slide, from back to front.</summary>
    /// <param name="context">Where to draw.</param>
    /// <param name="canvas">The rectangle of the whole slide.</param>
    /// <param name="blocks">The blocks with their text.</param>
    /// <param name="legible">Keeps the main text readable in a small drawing.</param>
    /// <param name="redraw">Called when a picture has arrived.</param>
    public static void DrawBlocks(DrawingContext context, Rect canvas, IReadOnlyList<SlideBlock> blocks, bool legible, Action redraw)
    {
        foreach (SlideBlock item in blocks)
        {
            using (context.PushOpacity(Math.Clamp(item.Block.Opacity, 0, 1)))
            {
                DrawBlock(context, canvas, item, legible, redraw);
            }
        }
    }

    /// <summary>The rectangle of a block in a drawing of the slide.</summary>
    public static Rect RectOf(ThemeBlock block, Rect canvas)
    {
        double scale = canvas.Width / ThemeLayout.CanvasWidth;
        return new Rect(canvas.X + (block.X * scale), canvas.Y + (block.Y * scale), Math.Max(0, block.Width * scale), Math.Max(0, block.Height * scale));
    }

    private static void DrawBlock(DrawingContext context, Rect canvas, SlideBlock item, bool legible, Action redraw)
    {
        ThemeBlock block = item.Block;
        double scale = canvas.Width / ThemeLayout.CanvasWidth;
        Rect rect = RectOf(block, canvas);
        double radius = Math.Min(block.CornerRadius * scale, Math.Min(rect.Width, rect.Height) / 2);
        if (!string.IsNullOrEmpty(block.FillColor))
        {
            context.DrawRectangle(new SolidColorBrush(ParseColor(block.FillColor, Tokens.Color("Ink"))), null, new RoundedRect(rect, radius));
        }

        if (block.Content == ThemeBlockContent.Picture && SlideImages.Get(block.ImagePath, redraw) is { } image)
        {
            using (context.PushClip(new RoundedRect(rect, radius)))
            {
                DrawPicture(context, image, rect, block.PictureFit);
            }
        }

        if (block.Style is { } style && !string.IsNullOrWhiteSpace(item.Text))
        {
            DrawText(context, canvas.Width, rect.Deflate(block.Padding * scale), block, style, item.Text, scale, legible && block.Content == ThemeBlockContent.Text);
        }

        double border = Math.Min(block.BorderWidth * scale, Math.Min(rect.Width, rect.Height) / 2);
        if (border > 0)
        {
            var pen = new Pen(new SolidColorBrush(ParseColor(block.BorderColor, Tokens.Color("Paper"))), border);
            context.DrawRectangle(null, pen, new RoundedRect(rect.Deflate(border / 2), Math.Max(0, radius - (border / 2))));
        }
    }

    private static void DrawText(DrawingContext context, double canvasWidth, Rect box, ThemeBlock block, TextStyle style, string text, double scale, bool legible)
    {
        if (box.Width < 2 || box.Height < 2)
        {
            return;
        }

        double wanted = Math.Max(0.5, style.FontSize * scale);
        double size = wanted;
        double minimum = wanted * MinimumShrink;
        bool shrink = block.ShrinkToFit;
        if (legible && canvasWidth < 400)
        {
            // The real size would be unreadable in a small drawing; larger letters that fit the block tell more.
            size = Math.Max(wanted, Math.Max(8, canvasWidth / 15.0));
            minimum = Math.Min(minimum, 6);
            shrink = true;
        }

        FormattedText Make(Color color)
        {
            var typeface = new Typeface(style.FontFamily, style.Italic ? FontStyle.Italic : FontStyle.Normal, style.Bold ? FontWeight.Bold : FontWeight.Normal);
            return new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, size, new SolidColorBrush(color))
            {
                MaxTextWidth = box.Width,
                LineHeight = size * Math.Clamp(block.LineSpacing, 0.5, 4),
                TextAlignment = style.Alignment switch
                {
                    DomainAlign.Left => Avalonia.Media.TextAlignment.Left,
                    DomainAlign.Right => Avalonia.Media.TextAlignment.Right,
                    _ => Avalonia.Media.TextAlignment.Center,
                },
            };
        }

        Color colour = ParseColor(style.Color, Tokens.Color("Paper"));
        FormattedText formatted = Make(colour);
        for (int i = 0; shrink && i < 14 && formatted.Height > box.Height + 0.5 && size > minimum; i++)
        {
            // The same steps as the engine, so that the lines break at the same words.
            size = Math.Max(minimum, size * Math.Clamp(Math.Sqrt(box.Height / formatted.Height), 0.5, 0.96));
            formatted = Make(colour);
        }

        double y = block.VerticalAlignment switch
        {
            DomainVAlign.Top => box.Y,
            DomainVAlign.Bottom => box.Bottom - formatted.Height,
            _ => box.Y + ((box.Height - formatted.Height) / 2),
        };
        var origin = new Point(box.X, y);
        if (canvasWidth >= EffectsWidth)
        {
            if (style.Shadow is { } shadow)
            {
                // The engine applies one distance, down and to the right.
                double offset = Math.Max(Math.Abs(shadow.OffsetX), Math.Abs(shadow.OffsetY)) * scale;
                context.DrawText(Make(ParseColor(shadow.Color, Tokens.Color("Scrim"))), origin + new Point(offset, offset));
            }

            if (style.Outline is { Width: > 0 } outline && formatted.BuildGeometry(origin) is { } geometry)
            {
                context.DrawGeometry(null, new Pen(new SolidColorBrush(ParseColor(outline.Color, Tokens.Color("Ink"))), outline.Width * scale, lineJoin: PenLineJoin.Round), geometry);
            }
        }

        context.DrawText(formatted, origin);
    }

    private static void DrawPicture(DrawingContext context, IImage image, Rect box, PictureFit fit)
    {
        Size size = image.Size;
        if (size.Width <= 0 || size.Height <= 0 || box.Width <= 0 || box.Height <= 0)
        {
            return;
        }

        if (fit == PictureFit.Stretch)
        {
            context.DrawImage(image, new Rect(size), box);
            return;
        }

        double across = box.Width / size.Width;
        double down = box.Height / size.Height;
        double factor = fit == PictureFit.Cover ? Math.Max(across, down) : Math.Min(across, down);
        Rect target = box.CenterRect(new Rect(size * factor));
        using (context.PushClip(box))
        {
            context.DrawImage(image, new Rect(size), target);
        }
    }

    /// <summary>A colour of a theme (#RRGGBB or #AARRGGBB).</summary>
    public static Color ParseColor(string? value, Color fallback) => value is not null && Color.TryParse(value, out Color c) ? c : fallback;
}
