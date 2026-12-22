// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Domain;
using DomainAlign = Pfc.Domain.TextAlignment;
using DomainVAlign = Pfc.Domain.VerticalAlignment;

namespace Pfc.Desktop.Controls;

/// <summary>
/// A slide drawn by the UI from its text and theme (deviation D-5): background colour, text scaled down from the 1920×1080
/// reference canvas, a label chip, and the live / next / preview outline. The colours of the slide come from its theme; the
/// colours of the chip and the outlines are design tokens.
/// <para>
/// With <see cref="ShowBar"/> the tile gets a footer bar in the colour of its section instead of the chip: slide number, full
/// section name, short label, and the state in a word (live, next, preview), so that the state never depends on colour alone.
/// </para>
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

    /// <summary>The slide, for the separate parts that the blocks of a theme show; without it they get the text, label and footer.</summary>
    public static readonly StyledProperty<Slide?> SlideProperty = AvaloniaProperty.Register<SlideThumbnail, Slide?>(nameof(Slide));

    /// <summary>True for the slide that is live (red outline).</summary>
    public static readonly StyledProperty<bool> IsLiveProperty = AvaloniaProperty.Register<SlideThumbnail, bool>(nameof(IsLive));

    /// <summary>True for the slide that comes next (dotted outline).</summary>
    public static readonly StyledProperty<bool> IsNextProperty = AvaloniaProperty.Register<SlideThumbnail, bool>(nameof(IsNext));

    /// <summary>True for the preview slide (amber outline).</summary>
    public static readonly StyledProperty<bool> IsPreviewProperty = AvaloniaProperty.Register<SlideThumbnail, bool>(nameof(IsPreview));

    /// <summary>True to hide the label chip.</summary>
    public static readonly StyledProperty<bool> HideLabelProperty = AvaloniaProperty.Register<SlideThumbnail, bool>(nameof(HideLabel));

    /// <summary>True to draw the footer bar (number, section name, label, state) below the picture instead of the label chip.</summary>
    public static readonly StyledProperty<bool> ShowBarProperty = AvaloniaProperty.Register<SlideThumbnail, bool>(nameof(ShowBar));

    /// <summary>Slide number shown in the bar.</summary>
    public static readonly StyledProperty<string?> NumberProperty = AvaloniaProperty.Register<SlideThumbnail, string?>(nameof(Number));

    /// <summary>Full section name shown in the bar ("Verse 1").</summary>
    public static readonly StyledProperty<string?> SectionNameProperty = AvaloniaProperty.Register<SlideThumbnail, string?>(nameof(SectionName));

    /// <summary>Colour group of the bar.</summary>
    public static readonly StyledProperty<SectionColorKind> SectionProperty = AvaloniaProperty.Register<SlideThumbnail, SectionColorKind>(nameof(Section), SectionColorKind.Other);

    /// <summary>The operator's own section colours (the stored text of the preferences).</summary>
    public static readonly StyledProperty<string?> ColorOverridesProperty = AvaloniaProperty.Register<SlideThumbnail, string?>(nameof(ColorOverrides));

    /// <summary>The word for the live slide.</summary>
    public static readonly StyledProperty<string?> LiveTextProperty = AvaloniaProperty.Register<SlideThumbnail, string?>(nameof(LiveText));

    /// <summary>The word for the next slide.</summary>
    public static readonly StyledProperty<string?> NextTextProperty = AvaloniaProperty.Register<SlideThumbnail, string?>(nameof(NextText));

    /// <summary>The word for the preview slide.</summary>
    public static readonly StyledProperty<string?> PreviewTextProperty = AvaloniaProperty.Register<SlideThumbnail, string?>(nameof(PreviewText));

    static SlideThumbnail()
    {
        AffectsRender<SlideThumbnail>(TextProperty, LabelProperty, FooterProperty, SlideThemeProperty, SlideProperty, IsLiveProperty, IsNextProperty, IsPreviewProperty, HideLabelProperty,
            ShowBarProperty, NumberProperty, SectionNameProperty, SectionProperty, ColorOverridesProperty, LiveTextProperty, NextTextProperty, PreviewTextProperty);
    }

    /// <summary>Footer bar instead of the label chip.</summary>
    public bool ShowBar { get => GetValue(ShowBarProperty); set => SetValue(ShowBarProperty, value); }

    /// <summary>Slide number in the bar.</summary>
    public string? Number { get => GetValue(NumberProperty); set => SetValue(NumberProperty, value); }

    /// <summary>Section name in the bar.</summary>
    public string? SectionName { get => GetValue(SectionNameProperty); set => SetValue(SectionNameProperty, value); }

    /// <summary>Colour group of the bar.</summary>
    public SectionColorKind Section { get => GetValue(SectionProperty); set => SetValue(SectionProperty, value); }

    /// <summary>The operator's own section colours.</summary>
    public string? ColorOverrides { get => GetValue(ColorOverridesProperty); set => SetValue(ColorOverridesProperty, value); }

    /// <summary>The word for the live slide.</summary>
    public string? LiveText { get => GetValue(LiveTextProperty); set => SetValue(LiveTextProperty, value); }

    /// <summary>The word for the next slide.</summary>
    public string? NextText { get => GetValue(NextTextProperty); set => SetValue(NextTextProperty, value); }

    /// <summary>The word for the preview slide.</summary>
    public string? PreviewText { get => GetValue(PreviewTextProperty); set => SetValue(PreviewTextProperty, value); }

    /// <summary>Slide text.</summary>
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    /// <summary>Label chip text.</summary>
    public string? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    /// <summary>Footer line.</summary>
    public string? Footer { get => GetValue(FooterProperty); set => SetValue(FooterProperty, value); }

    /// <summary>Theme.</summary>
    public Theme? SlideTheme { get => GetValue(SlideThemeProperty); set => SetValue(SlideThemeProperty, value); }

    /// <summary>The slide.</summary>
    public Slide? Slide { get => GetValue(SlideProperty); set => SetValue(SlideProperty, value); }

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
        double bar = ShowBar ? Math.Min(SlideGridViewModel.TileBarHeight, bounds.Height / 2) : 0;
        var picture = new Rect(0, 0, bounds.Width, bounds.Height - bar);
        using (context.PushClip(round))
        {
            using (context.PushClip(picture))
            {
                Slide slide = Slide ?? new Slide(Label ?? string.Empty, Text ?? string.Empty, Footer);
                // An image slide covers the background of its theme.
                SlidePainter.DrawBackground(context, picture, slide.ImagePath is null ? theme : theme with { BackgroundImagePath = null }, InvalidateVisual);
                if (theme.Blocks is null || slide.ImagePath is not null)
                {
                    DrawText(context, picture, theme, scale);
                }
                else
                {
                    SlidePainter.DrawBlocks(context, FitCanvas(picture), ThemeLayout.Resolve(theme, slide), legible: true, InvalidateVisual);
                }
            }

            if (ShowBar)
            {
                DrawBar(context, new Rect(0, picture.Height, bounds.Width, bar));
            }
            else
            {
                DrawLabel(context, bounds);
            }
        }

        DrawOutline(context, bounds, IsLive, IsNext, IsPreview, idleEdge: true);
    }

    /// <summary>The largest 16:9 rectangle in the middle of the picture.</summary>
    private static Rect FitCanvas(Rect picture)
    {
        double width = Math.Min(picture.Width, picture.Height * ThemeLayout.CanvasWidth / ThemeLayout.CanvasHeight);
        return picture.CenterRect(new Rect(0, 0, width, width * ThemeLayout.CanvasHeight / ThemeLayout.CanvasWidth));
    }

    /// <summary>The footer bar: number and section name on the left; on the right the state in a word, or else the short label.</summary>
    private void DrawBar(DrawingContext context, Rect bar)
    {
        SectionColorKind kind = Section;
        string? overrides = ColorOverrides;
        IBrush ink = SectionBrushes.TextOn(kind, overrides);
        context.DrawRectangle(SectionBrushes.Fill(kind, overrides), null, bar);

        const double Pad = 6;
        double right = bar.Right - Pad;
        string? state = IsLive ? LiveText : IsNext ? NextText : IsPreview ? PreviewText : null;
        if (!string.IsNullOrEmpty(state))
        {
            // Live: a white plate with dark red letters, so that it stands out in colour and in grey. Preview: amber. Next: the word alone.
            IBrush? plate = IsLive ? Tokens.Brush("Paper") : IsNext ? null : Tokens.Brush("Warn");
            IBrush letters = IsLive ? Tokens.Brush("LiveFill") : IsNext ? ink : Tokens.Brush("Ink");
            FormattedText ft = Line(state, 10.5, FontWeight.Bold, letters, double.PositiveInfinity);
            double width = ft.Width + (plate is null ? 0 : 10);
            if (width <= bar.Width - (2 * Pad))
            {
                var box = new Rect(right - width, bar.Y + ((bar.Height - 16) / 2), width, 16);
                if (plate is not null)
                {
                    context.DrawRectangle(plate, null, new RoundedRect(box, 3));
                }

                context.DrawText(ft, new Point(box.X + ((box.Width - ft.Width) / 2), bar.Y + ((bar.Height - ft.Height) / 2)));
                right = box.X - Pad;
            }
        }

        double x = bar.X + Pad;
        if (!string.IsNullOrEmpty(Number) && right - x > 12)
        {
            FormattedText number = Line(Number, 11, FontWeight.Normal, ink, right - x);
            context.DrawText(number, new Point(x, bar.Y + ((bar.Height - number.Height) / 2)));

            x += number.Width + Pad;
        }

        string? label = Label;
        string? name = string.IsNullOrEmpty(SectionName) ? null : SectionName;
        FormattedText? shortLabel = state is null && !string.IsNullOrEmpty(label) && label != name ? Line(label, 11, FontWeight.Normal, ink, double.PositiveInfinity) : null;
        if (name is not null && right - x > 16)
        {
            // The short label gives way when the name needs the room.
            FormattedText full = Line(name, 12, FontWeight.SemiBold, ink, double.PositiveInfinity);
            if (shortLabel is not null && full.Width + shortLabel.Width + Pad > right - x)
            {
                shortLabel = null;
            }

            FormattedText text = Line(name, 12, FontWeight.SemiBold, ink, right - x - (shortLabel is null ? 0 : shortLabel.Width + Pad));
            context.DrawText(text, new Point(x, bar.Y + ((bar.Height - text.Height) / 2)));
        }

        if (shortLabel is not null && shortLabel.Width <= right - x)
        {
            context.DrawText(shortLabel, new Point(right - shortLabel.Width, bar.Y + ((bar.Height - shortLabel.Height) / 2)));
        }
    }

    private static FormattedText Line(string text, double size, FontWeight weight, IBrush brush, double maxWidth)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Inter", FontStyle.Normal, weight), size, brush)
        {
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        if (!double.IsPositiveInfinity(maxWidth))
        {
            ft.MaxTextWidth = Math.Max(1, maxWidth);
        }

        return ft;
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

    /// <summary>
    /// The outline that tells the state of a slide: a red ring for live, a dashed light-blue line for next, an amber ring for the
    /// preview. Shared with the rows of the text view (<see cref="SlideStateRing"/>).
    /// </summary>
    internal static void DrawOutline(DrawingContext context, Rect bounds, bool live, bool next, bool preview, bool idleEdge)
    {
        if (live)
        {
            var pen = new Pen(Tokens.Brush("LiveRed"), 3);
            context.DrawRectangle(null, pen, new RoundedRect(bounds.Deflate(1.5), Radius));
        }
        else if (next)
        {
            var pen = new Pen(Tokens.Brush("AccentText"), 2) { DashStyle = new DashStyle([3, 2.5], 0) };
            context.DrawRectangle(null, pen, new RoundedRect(bounds.Deflate(1), Radius));
        }
        else if (preview)
        {
            var pen = new Pen(Tokens.Brush("Warn"), 3);
            context.DrawRectangle(null, pen, new RoundedRect(bounds.Deflate(1.5), Radius));
        }
        else if (idleEdge)
        {
            var pen = new Pen(Tokens.Brush("SlideEdge"), 1);
            context.DrawRectangle(null, pen, new RoundedRect(bounds.Deflate(0.5), Radius));
        }
    }

    private static Color ParseColor(string value, Color fallback) => SlidePainter.ParseColor(value, fallback);
}

/// <summary>The state outline of <see cref="SlideThumbnail"/> on its own, for a row that is not a drawn slide (text view).</summary>
public sealed class SlideStateRing : Control
{
    /// <summary>Live.</summary>
    public static readonly StyledProperty<bool> IsLiveProperty = SlideThumbnail.IsLiveProperty.AddOwner<SlideStateRing>();

    /// <summary>Next.</summary>
    public static readonly StyledProperty<bool> IsNextProperty = SlideThumbnail.IsNextProperty.AddOwner<SlideStateRing>();

    /// <summary>Preview.</summary>
    public static readonly StyledProperty<bool> IsPreviewProperty = SlideThumbnail.IsPreviewProperty.AddOwner<SlideStateRing>();

    static SlideStateRing()
    {
        AffectsRender<SlideStateRing>(IsLiveProperty, IsNextProperty, IsPreviewProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<SlideStateRing>(false);
    }

    /// <summary>Live.</summary>
    public bool IsLive { get => GetValue(IsLiveProperty); set => SetValue(IsLiveProperty, value); }

    /// <summary>Next.</summary>
    public bool IsNext { get => GetValue(IsNextProperty); set => SetValue(IsNextProperty, value); }

    /// <summary>Preview.</summary>
    public bool IsPreview { get => GetValue(IsPreviewProperty); set => SetValue(IsPreviewProperty, value); }

    /// <inheritdoc />
    public override void Render(DrawingContext context) =>
        SlideThumbnail.DrawOutline(context, new Rect(Bounds.Size), IsLive, IsNext, IsPreview, idleEdge: false);
}
