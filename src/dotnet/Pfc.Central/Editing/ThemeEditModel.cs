// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using Pfc.Central.Contracts;
using Pfc.Domain;

namespace Pfc.Central.Editing;

/// <summary>A block of text in the theme editor.</summary>
public sealed class TextStyleEdit
{
    public string FontFamily { get; set; } = string.Empty;
    public double FontSize { get; set; }
    public string Color { get; set; } = string.Empty;
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public TextAlignment Alignment { get; set; }
    public bool HasShadow { get; set; }
    public double ShadowX { get; set; } = 2;
    public double ShadowY { get; set; } = 2;
    public double ShadowBlur { get; set; } = 6;
    public string ShadowColor { get; set; } = "#CC000000";
    public bool HasOutline { get; set; }
    public double OutlineWidth { get; set; } = 2;
    public string OutlineColor { get; set; } = "#000000";

    public static TextStyleEdit From(TextStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);
        var edit = new TextStyleEdit
        {
            FontFamily = style.FontFamily,
            FontSize = style.FontSize,
            Color = style.Color,
            Bold = style.Bold,
            Italic = style.Italic,
            Alignment = style.Alignment,
            HasShadow = style.Shadow is not null,
            HasOutline = style.Outline is not null,
        };
        if (style.Shadow is { } shadow)
        {
            (edit.ShadowX, edit.ShadowY, edit.ShadowBlur, edit.ShadowColor) = (shadow.OffsetX, shadow.OffsetY, shadow.Blur, shadow.Color);
        }

        if (style.Outline is { } outline)
        {
            (edit.OutlineWidth, edit.OutlineColor) = (outline.Width, outline.Color);
        }

        return edit;
    }

    public TextStyle ToStyle() => new(
        FontFamily.Trim(), FontSize, Color.Trim(), Bold, Italic, Alignment,
        HasShadow ? new TextShadow(ShadowX, ShadowY, ShadowBlur, ShadowColor.Trim()) : null,
        HasOutline ? new TextOutline(OutlineWidth, OutlineColor.Trim()) : null);

    internal void Validate(string what, List<string> problems)
    {
        if (!CssGuard.IsFontFamily(FontFamily.Trim()))
        {
            problems.Add($"{what}: the font family may hold letters, digits, spaces, hyphens, underscores and full stops.");
        }

        if (FontSize is not (>= 8 and <= 400))
        {
            problems.Add($"{what}: the font size is between 8 and 400.");
        }

        if (!CssGuard.IsColor(Color.Trim()))
        {
            problems.Add($"{what}: the colour is written as #RRGGBB or #AARRGGBB.");
        }

        if (HasShadow && (!CssGuard.IsColor(ShadowColor.Trim()) || ShadowX is not (>= -100 and <= 100) || ShadowY is not (>= -100 and <= 100) || ShadowBlur is not (>= 0 and <= 100)))
        {
            problems.Add($"{what}: the shadow needs a colour, offsets from -100 to 100 and a blur from 0 to 100.");
        }

        if (HasOutline && (!CssGuard.IsColor(OutlineColor.Trim()) || OutlineWidth is not (>= 0 and <= 50)))
        {
            problems.Add($"{what}: the outline needs a colour and a width from 0 to 50.");
        }
    }
}

/// <summary>The form of the theme editor, mapped from and to <see cref="ThemePayload"/>.</summary>
public sealed class ThemeEditModel
{
    private Theme _source = new();

    /// <summary>
    /// The theme is laid out with blocks in the application. This form keeps that layout and only edits the name, the background and
    /// the division into slides.
    /// </summary>
    public bool HasBlocks => _source.Blocks is not null;

    public string Name { get; set; } = string.Empty;
    public TextStyleEdit Text { get; private set; } = new();
    public TextStyleEdit Footer { get; private set; } = new();
    public VerticalAlignment VerticalAlignment { get; set; }
    public double MarginLeft { get; set; }
    public double MarginTop { get; set; }
    public double MarginRight { get; set; }
    public double MarginBottom { get; set; }
    public string BackgroundColor { get; set; } = string.Empty;
    public Guid? BackgroundMediaId { get; set; }
    public int MaxLinesPerSlide { get; set; }
    public int ApproxCharsPerLine { get; set; }
    public bool FooterEnabled { get; set; }

    public static ThemeEditModel From(ThemePayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        Theme theme = payload.Theme;
        return new ThemeEditModel
        {
            _source = theme,
            Name = theme.Name,
            Text = TextStyleEdit.From(theme.Text),
            Footer = TextStyleEdit.From(theme.FooterStyle),
            VerticalAlignment = theme.VerticalAlignment,
            MarginLeft = theme.Margins.Left,
            MarginTop = theme.Margins.Top,
            MarginRight = theme.Margins.Right,
            MarginBottom = theme.Margins.Bottom,
            BackgroundColor = theme.BackgroundColor,
            BackgroundMediaId = payload.BackgroundMediaId,
            MaxLinesPerSlide = theme.MaxLinesPerSlide,
            ApproxCharsPerLine = theme.ApproxCharsPerLine,
            FooterEnabled = theme.FooterEnabled,
        };
    }

    public static ThemeEditModel New() => From(ThemePayload.From(Theme.Default with { Name = "New theme" }));

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(Name))
        {
            problems.Add("Give the theme a name.");
        }

        if (!HasBlocks)
        {
            Text.Validate("Text", problems);
            Footer.Validate("Footer", problems);
        }

        if (!CssGuard.IsColor(BackgroundColor.Trim()))
        {
            problems.Add("Background: the colour is written as #RRGGBB or #AARRGGBB.");
        }

        if (!HasBlocks && (MarginLeft is not (>= 0 and <= 1920) || MarginRight is not (>= 0 and <= 1920) || !(MarginLeft + MarginRight < 1920)))
        {
            problems.Add("The left and right margins must leave room on a width of 1920.");
        }

        if (!HasBlocks && (MarginTop is not (>= 0 and <= 1080) || MarginBottom is not (>= 0 and <= 1080) || !(MarginTop + MarginBottom < 1080)))
        {
            problems.Add("The top and bottom margins must leave room on a height of 1080.");
        }

        if (MaxLinesPerSlide is < 0 or > 50)
        {
            problems.Add("Lines per slide is between 0 (no limit) and 50.");
        }

        if (ApproxCharsPerLine is < 10 or > 200)
        {
            problems.Add("Characters per line is between 10 and 200.");
        }

        return problems;
    }

    public ThemePayload ToPayload() => ThemePayload.From(
        HasBlocks
            ? _source with { Name = Name.Trim(), BackgroundColor = BackgroundColor.Trim(), MaxLinesPerSlide = MaxLinesPerSlide, ApproxCharsPerLine = ApproxCharsPerLine }
            : _source with
        {
            Name = Name.Trim(),
            Text = Text.ToStyle(),
            FooterStyle = Footer.ToStyle(),
            VerticalAlignment = VerticalAlignment,
            Margins = new Margins(MarginLeft, MarginTop, MarginRight, MarginBottom),
            BackgroundColor = BackgroundColor.Trim(),
            MaxLinesPerSlide = MaxLinesPerSlide,
            ApproxCharsPerLine = ApproxCharsPerLine,
            FooterEnabled = FooterEnabled,
        },
        BackgroundMediaId);
}

/// <summary>The style attributes of a preview of a theme. Every value passes <see cref="CssGuard"/>.</summary>
public static class ThemePreviewStyle
{
    public static string Slide(ThemePayload payload, string? backgroundHash)
    {
        ArgumentNullException.ThrowIfNull(payload);
        Theme theme = payload.Theme;
        var css = new StringBuilder("background-color:").Append(CssGuard.Color(theme.BackgroundColor)).Append(';');
        if (backgroundHash is { Length: 64 } && backgroundHash.All(char.IsAsciiHexDigitLower))
        {
            css.Append("background-image:url('/files/").Append(backgroundHash).Append("');");
        }

        return css.ToString();
    }

    /// <summary>One block of a theme that is laid out with blocks.</summary>
    public static string Block(ThemeBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        string justify = block.VerticalAlignment switch
        {
            VerticalAlignment.Top => "flex-start",
            VerticalAlignment.Bottom => "flex-end",
            _ => "center",
        };
        var css = new StringBuilder(string.Create(CultureInfo.InvariantCulture,
            $"left:{CssGuard.Canvas(block.X)};top:{CssGuard.Canvas(block.Y)};width:{CssGuard.Canvas(block.Width)};height:{CssGuard.Canvas(block.Height)};"));
        css.Append(CultureInfo.InvariantCulture, $"justify-content:{justify};padding:{CssGuard.Canvas(Math.Max(0, block.Padding))};border-radius:{CssGuard.Canvas(Math.Max(0, block.CornerRadius))};");
        css.Append(CultureInfo.InvariantCulture, $"opacity:{Math.Clamp(block.Opacity, 0, 1):0.###};line-height:{Math.Clamp(block.LineSpacing, 0.5, 4):0.###};");
        if (block.FillColor is not null)
        {
            css.Append("background-color:").Append(CssGuard.Color(block.FillColor)).Append(';');
        }

        if (block.BorderWidth > 0)
        {
            css.Append("border:").Append(CssGuard.Canvas(block.BorderWidth)).Append(" solid ").Append(CssGuard.Color(block.BorderColor, "#FFFFFF")).Append(';');
        }

        return block.Style is { } style ? css.Append(Text(style)).ToString() : css.ToString();
    }

    /// <summary>A slide that has something for every kind of block.</summary>
    public static Slide Sample { get; } = new("1", "Sample text\nA second line of sample text", "Footer text · example.org", Fields: new SlideFields
    {
        Title = "Title",
        Subtitle = "Subtitle",
        Authors = "Authors",
        Copyright = "© Copyright line",
        Reference = "Reference 1:2-3",
        Translation = "Translation",
        Number = 1,
        Count = 4,
    });

    /// <summary>The area of the main text: the margins and the vertical placement.</summary>
    public static string Area(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        string justify = theme.VerticalAlignment switch
        {
            VerticalAlignment.Top => "flex-start",
            VerticalAlignment.Bottom => "flex-end",
            _ => "center",
        };
        Margins m = theme.Margins;
        return $"left:{CssGuard.Canvas(m.Left)};top:{CssGuard.Canvas(m.Top)};right:{CssGuard.Canvas(m.Right)};bottom:{CssGuard.Canvas(m.Bottom)};justify-content:{justify};";
    }

    public static string Footer(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        Margins m = theme.Margins;
        double bottom = Math.Max(0, (m.Bottom - (theme.FooterStyle.FontSize * 1.5)) / 2);
        return $"left:{CssGuard.Canvas(m.Left)};right:{CssGuard.Canvas(m.Right)};bottom:{CssGuard.Canvas(bottom)};" + Text(theme.FooterStyle);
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
