// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Pfc.Domain;
using DomainAlign = Pfc.Domain.TextAlignment;
using DomainVAlign = Pfc.Domain.VerticalAlignment;

namespace Pfc.Desktop.Controls;

/// <summary>
/// A slide drawn by the UI from its text and theme (deviation D-5): background colour, text scaled down from the 1920×1080
/// reference canvas, a label chip, and the live / next / preview outline. The colours of the slide come from its theme; the
/// colours of the chip and the outlines are design tokens.
/// </summary>
public sealed class SlideThumbnail : Control
{
    private const double Radius = 2;

    /// <summary>Slide text.</summary>
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<SlideThumbnail, string?>(nameof(Text));

    /// <summary>Label chip text.</summary>
    public static readonly StyledProperty<string?> LabelProperty = AvaloniaProperty.Register<SlideThumbnail, string?>(nameof(Label));

    /// <summary>Footer line (drawn only when the thumbnail is large enough to read it).</summary>
    public static readonly StyledProperty<string?> FooterProperty = AvaloniaProperty.Register<SlideThumbnail, string?>(nameof(Footer));

    /// <summary>The theme to draw with.</summary>
    public static readonly StyledProperty<Theme?> SlideThemeProperty = AvaloniaProperty.Register<SlideThumbnail, Theme?>(nameof(SlideTheme));

    /// <summary>True for the slide that is live (red outline).</summary>
    public static readonly StyledProperty<bool> IsLiveProperty = AvaloniaProperty.Register<SlideThumbnail, bool>(nameof(IsLive));

    /// <summary>True for the slide that comes next (dotted outline).</summary>
    public static readonly StyledProperty<bool> IsNextProperty = AvaloniaProperty.Register<SlideThumbnail, bool>(nameof(IsNext));

    /// <summary>True for the preview slide (blue outline).</summary>
    public static readonly StyledProperty<bool> IsPreviewProperty = AvaloniaProperty.Register<SlideThumbnail, bool>(nameof(IsPreview));

    /// <summary>True to hide the label chip.</summary>
    public static readonly StyledProperty<bool> HideLabelProperty = AvaloniaProperty.Register<SlideThumbnail, bool>(nameof(HideLabel));

    static SlideThumbnail()
    {
        AffectsRender<SlideThumbnail>(TextProperty, LabelProperty, FooterProperty, SlideThemeProperty, IsLiveProperty, IsNextProperty, IsPreviewProperty, HideLabelProperty);
    }

    /// <summary>Slide text.</summary>
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    /// <summary>Label chip text.</summary>
    public string? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    /// <summary>Footer line.</summary>
    public string? Footer { get => GetValue(FooterProperty); set => SetValue(FooterProperty, value); }

    /// <summary>Theme.</summary>
    public Theme? SlideTheme { get => GetValue(SlideThemeProperty); set => SetValue(SlideThemeProperty, value); }

    /// <summary>Live outline.</summary>
    public bool IsLive { get => GetValue(IsLiveProperty); set => SetValue(IsLiveProperty, value); }

    /// <summary>Next outline.</summary>
    public bool IsNext { get => GetValue(IsNextProperty); set => SetValue(IsNextProperty, value); }

    /// <summary>Preview outline.</summary>
    public bool IsPreview { get => GetValue(IsPreviewProperty); set => SetValue(IsPreviewProperty, value); }

    /// <summary>Hides the label chip.</summary>
    public bool HideLabel { get => GetValue(HideLabelProperty); set => SetValue(HideLabelProperty, value); }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        Rect bounds = new(Bounds.Size);
        if (bounds.Width < 4 || bounds.Height < 4)
        {
            return;
        }

        Theme theme = SlideTheme ?? Pfc.Domain.Theme.Default;
        double scale = bounds.Width / 1920.0;
        var round = new RoundedRect(bounds, Radius);
        using (context.PushClip(bounds))
        {
            context.DrawRectangle(new SolidColorBrush(ParseColor(theme.BackgroundColor, Tokens.Color("Ink"))), null, round);
            DrawText(context, bounds, theme, scale);
            DrawLabel(context, bounds);
        }

        DrawOutline(context, bounds);
    }

    private void DrawText(DrawingContext context, Rect bounds, Theme theme, double scale)
    {
        string text = Text ?? string.Empty;
        TextStyle style = theme.Text;
        Margins m = theme.Margins;
        double left = Math.Max(4, m.Left * scale);
        double right = Math.Max(4, m.Right * scale);
        double top = Math.Max(4, m.Top * scale);
        double bottom = Math.Max(4, m.Bottom * scale);
        double boxWidth = bounds.Width - left - right;
        double boxHeight = bounds.Height - top - bottom;
        if (boxWidth < 8 || boxHeight < 8)
        {
            return;
        }

        string? footer = bounds.Width >= 400 && theme.FooterEnabled ? Footer : null;
        if (footer is not null)
        {
            double fs = Math.Max(7, theme.FooterStyle.FontSize * scale);
            FormattedText ft = Make(footer, theme.FooterStyle, fs, boxWidth, fs * 2.4, ParseColor(theme.FooterStyle.Color, Tokens.Color("Paper")), true);
            context.DrawText(ft, new Point(left, bounds.Height - (ft.Height + (bottom * 0.3))));
        }

        if (text.Length == 0)
        {
            return;
        }

        // Legibility: the real size would be unreadable in a small thumbnail, so never go below 8 px, and shrink to fit.
        double minimum = bounds.Width < 400 ? Math.Max(8, bounds.Width / 15.0) : 8;
        double size = Math.Max(minimum, style.FontSize * scale);
        FormattedText formatted = Make(text, style, size, boxWidth, double.PositiveInfinity, ParseColor(style.Color, Tokens.Color("Paper")), false);
        while (formatted.Height > boxHeight && size > 6)
        {
            size *= 0.92;
            formatted = Make(text, style, size, boxWidth, double.PositiveInfinity, ParseColor(style.Color, Tokens.Color("Paper")), false);
        }

        double y = theme.VerticalAlignment switch
        {
            DomainVAlign.Top => top,
            DomainVAlign.Bottom => top + Math.Max(0, boxHeight - formatted.Height),
            _ => top + Math.Max(0, (boxHeight - formatted.Height) / 2),
        };

        if (style.Shadow is { } shadow && bounds.Width >= 140)
        {
            double o = Math.Max(1, shadow.OffsetX * scale);
            FormattedText sh = Make(text, style, size, boxWidth, double.PositiveInfinity, ParseColor(shadow.Color, Tokens.Color("Scrim")), false);
            context.DrawText(sh, new Point(left + o, y + o));
        }

        context.DrawText(formatted, new Point(left, y));
    }

    private static FormattedText Make(string text, TextStyle style, double size, double maxWidth, double maxHeight, Color color, bool footer)
    {
        var typeface = new Typeface(style.FontFamily, style.Italic ? FontStyle.Italic : FontStyle.Normal, style.Bold ? FontWeight.Bold : FontWeight.Normal);
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, size, new SolidColorBrush(color))
        {
            MaxTextWidth = Math.Max(1, maxWidth),
            TextAlignment = style.Alignment switch
            {
                DomainAlign.Left => Avalonia.Media.TextAlignment.Left,
                DomainAlign.Right => Avalonia.Media.TextAlignment.Right,
                _ => Avalonia.Media.TextAlignment.Center,
            },
        };
        if (!double.IsPositiveInfinity(maxHeight))
        {
            ft.MaxTextHeight = Math.Max(1, maxHeight);
        }

        _ = footer;
        return ft;
    }

    private void DrawLabel(DrawingContext context, Rect bounds)
    {
        if (HideLabel || string.IsNullOrEmpty(Label))
        {
            return;
        }

        double fs = bounds.Width >= 260 ? 13 : 11;
        var ft = new FormattedText(Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Inter", FontStyle.Normal, FontWeight.SemiBold), fs, Tokens.Brush("TextOnColor"));
        var chip = new Rect(5, 5, ft.Width + 12, ft.Height + 4);
        context.DrawRectangle(Tokens.Brush("Scrim"), new Pen(Tokens.Brush("SlideEdge"), 1), new RoundedRect(chip, Radius));
        context.DrawText(ft, new Point(chip.X + 6, chip.Y + 2));
    }

    private void DrawOutline(DrawingContext context, Rect bounds)
    {
        if (IsLive)
        {
            var pen = new Pen(Tokens.Brush("LiveRed"), 3);
            context.DrawRectangle(null, pen, new RoundedRect(bounds.Deflate(1.5), Radius));
        }
        else if (IsNext)
        {
            var pen = new Pen(Tokens.Brush("AccentText"), 2.5) { DashStyle = new DashStyle([1.5, 1.5], 0), LineCap = PenLineCap.Round };
            context.DrawRectangle(null, pen, new RoundedRect(bounds.Deflate(1.25), Radius));
        }
        else if (IsPreview)
        {
            var pen = new Pen(Tokens.Brush("Warn"), 3);
            context.DrawRectangle(null, pen, new RoundedRect(bounds.Deflate(1.5), Radius));
        }
        else
        {
            var pen = new Pen(Tokens.Brush("SlideEdge"), 1);
            context.DrawRectangle(null, pen, new RoundedRect(bounds.Deflate(0.5), Radius));
        }
    }

    private static Color ParseColor(string value, Color fallback) => Color.TryParse(value, out Color c) ? c : fallback;
}
