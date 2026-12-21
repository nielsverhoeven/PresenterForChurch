// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Pfc.Domain;
using Pfc.Show;
using Pb = Pfc.Engine.V1;

namespace Pfc.Engine.Client;

/// <summary>
/// Maps the engine-independent <see cref="SceneModel"/> to the declarative <see cref="Pb.Scene"/> of engine/v1.
/// Domain sizes are pixels on a 1920×1080 reference canvas; the engine takes fractions of the output size, so
/// <c>size = px / 1080</c>, <c>margin_x = px / 1920</c>, <c>margin_y = px / 1080</c>.
/// </summary>
/// <remarks>
/// Approximations (the engine has symmetric margins): <c>margin_x</c> is the mean of the left and right margin;
/// <c>margin_y</c> is the top margin for top-aligned text, the bottom margin for bottom-aligned text and the mean of
/// both for centred text. The shadow offset is the larger of X and Y. The engine derives the lower third subtitle
/// from the title style and ignores <see cref="LowerThirdScene.SubtitleStyle"/>; labels are not drawn by the engine.
/// An image slide becomes the background image of the scene (fit: contain).
/// </remarks>
public static class SceneMapper
{
    /// <summary>Width of the reference canvas.</summary>
    public const double ReferenceWidth = 1920;

    /// <summary>Height of the reference canvas.</summary>
    public const double ReferenceHeight = 1080;

    private const float LowerThirdMarginX = 96f / 1920f;
    private const float LowerThirdMarginY = 90f / 1080f;
    private const float AnnouncementMargin = 0.05f;
    private const float MessageMarginY = 0.03f;
    private const float FooterMarginY = 24f / 1080f;

    /// <summary>Maps a scene.</summary>
    public static Pb.Scene Map(SceneModel scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var result = new Pb.Scene
        {
            Blank = scene.Blank,
            Background = MapBackground(scene.Background, scene.Slide?.ImagePath),
        };
        if (scene.Slide is { } slide && string.IsNullOrEmpty(slide.ImagePath))
        {
            result.Slide = MapSlide(slide);
        }

        if (scene.LowerThird is { } lt)
        {
            Pb.TextStyle style = MapStyle(lt.TitleStyle, VerticalAlignment.Bottom, LowerThirdMarginX, LowerThirdMarginY);
            style.Halign = Pb.HAlign.HLeft;
            result.LowerThird = new Pb.LowerThird { Title = lt.Title, Subtitle = lt.Subtitle ?? string.Empty, Style = style };
        }

        if (scene.Announcement is { } an)
        {
            result.Announcement = new Pb.Announcement
            {
                ImagePath = an.ImagePath ?? string.Empty,
                Text = an.Text ?? string.Empty,
                Style = MapStyle(an.Style, VerticalAlignment.Middle, AnnouncementMargin, AnnouncementMargin),
            };
        }

        if (scene.Overlay is { } ov)
        {
            result.Overlay = new Pb.Overlay { LogoVisible = ov.LogoVisible, LogoPath = ov.LogoPath ?? string.Empty };
        }

        if (scene.Message is { } msg)
        {
            result.Message = new Pb.Message
            {
                Text = msg.Text,
                Style = MapStyle(msg.Style, VerticalAlignment.Top, AnnouncementMargin, MessageMarginY),
            };
        }

        result.Stage = new Pb.StageContent
        {
            CurrentText = scene.Stage.CurrentText,
            NextText = scene.Stage.NextText,
            ItemTitle = scene.Stage.ItemTitle ?? string.Empty,
            ShowClock = scene.Stage.ShowClock,
            StageMessage = scene.Stage.Message ?? string.Empty,
            Layout = 0,
        };
        return result;
    }

    /// <summary>Maps a scene with the theme's own margins for the main text.</summary>
    private static Pb.TextSlide MapSlide(SlideScene slide)
    {
        (float mx, float my) = MarginsFor(slide.Margins, slide.VerticalAlignment);
        Pb.TextStyle style = MapStyle(slide.Style, slide.VerticalAlignment, mx, my);
        style.AutoShrink = true;
        Pb.TextStyle footerStyle = MapStyle(slide.FooterStyle, VerticalAlignment.Bottom, mx, FooterMarginY);
        return new Pb.TextSlide
        {
            Text = slide.Text,
            Style = style,
            Footer = slide.Footer ?? string.Empty,
            FooterStyle = footerStyle,
            Label = slide.Label,
        };
    }

    private static Pb.Background MapBackground(BackgroundScene background, string? slideImage)
    {
        var bg = new Pb.Background { Color = ParseColor(background.Color, 0, 0, 0) };
        if (!string.IsNullOrEmpty(slideImage))
        {
            bg.ImagePath = slideImage;
            bg.Fit = Pb.ImageFit.Contain;
        }
        else if (!string.IsNullOrEmpty(background.ImagePath))
        {
            bg.ImagePath = background.ImagePath;
            bg.Fit = Pb.ImageFit.Cover;
        }

        return bg;
    }

    /// <summary>Maps a text style; <paramref name="marginX"/> and <paramref name="marginY"/> are fractions of the output.</summary>
    public static Pb.TextStyle MapStyle(Domain.TextStyle style, VerticalAlignment vertical, float marginX, float marginY)
    {
        ArgumentNullException.ThrowIfNull(style);
        var s = new Pb.TextStyle
        {
            FontFamily = style.FontFamily ?? string.Empty,
            Size = (float)(style.FontSize / ReferenceHeight),
            Color = ParseColor(style.Color, 255, 255, 255),
            Bold = style.Bold,
            Italic = style.Italic,
            Halign = style.Alignment switch
            {
                TextAlignment.Left => Pb.HAlign.HLeft,
                TextAlignment.Right => Pb.HAlign.HRight,
                _ => Pb.HAlign.HCenter,
            },
            Valign = vertical switch
            {
                VerticalAlignment.Top => Pb.VAlign.VTop,
                VerticalAlignment.Bottom => Pb.VAlign.VBottom,
                _ => Pb.VAlign.VMiddle,
            },
            MarginX = marginX,
            MarginY = marginY,
        };
        if (style.Shadow is { } sh)
        {
            s.Shadow = new Pb.Shadow
            {
                Color = ParseColor(sh.Color, 0, 0, 0),
                Offset = (float)(Math.Max(Math.Abs(sh.OffsetX), Math.Abs(sh.OffsetY)) / ReferenceHeight),
                Blur = (float)(sh.Blur / ReferenceHeight),
            };
        }

        if (style.Outline is { Width: > 0 } o)
        {
            s.OutlineWidth = (float)(o.Width / ReferenceHeight);
            s.OutlineColor = ParseColor(o.Color, 0, 0, 0);
        }

        return s;
    }

    private static (float X, float Y) MarginsFor(Margins m, VerticalAlignment vertical)
    {
        float x = (float)((m.Left + m.Right) / 2 / ReferenceWidth);
        double y = vertical switch
        {
            VerticalAlignment.Top => m.Top,
            VerticalAlignment.Bottom => m.Bottom,
            _ => (m.Top + m.Bottom) / 2,
        };
        return (x, (float)(y / ReferenceHeight));
    }

    /// <summary>Parses <c>#RRGGBB</c> or <c>#AARRGGBB</c>; anything else gives the fallback colour. Alpha 255 is left out (opaque).</summary>
    public static Pb.Color ParseColor(string? text, byte fallbackR, byte fallbackG, byte fallbackB)
    {
        var fallback = new Pb.Color { R = fallbackR, G = fallbackG, B = fallbackB };
        if (string.IsNullOrWhiteSpace(text) || text[0] != '#')
        {
            return fallback;
        }

        ReadOnlySpan<char> hex = text.AsSpan(1);
        if (hex.Length is not (6 or 8) || !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint v))
        {
            return fallback;
        }

        byte a = hex.Length == 8 ? (byte)(v >> 24) : (byte)255;
        var c = new Pb.Color { R = (v >> 16) & 0xFF, G = (v >> 8) & 0xFF, B = v & 0xFF };
        if (a != 255)
        {
            c.A = a;
        }

        return c;
    }
}
