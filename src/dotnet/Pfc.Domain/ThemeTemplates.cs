// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Domain;

/// <summary>A ready-made start for a new theme. The user interface translates <see cref="Key"/>.</summary>
public sealed record ThemeTemplate(string Key, ThemeKind Kind, Theme Theme);

/// <summary>The built-in starting points, per kind of theme.</summary>
public static class ThemeTemplates
{
    private const string White = "#FFFFFF";
    private const string Soft = "#C8D0DA";
    private const string Dark = "#10151C";
    private const string Accent = "#5B9BD5";

    private static readonly TextShadow Shadow = new(2, 2, 6, "#CC000000");

    /// <summary>All templates; the first of a kind is the usual choice.</summary>
    public static IReadOnlyList<ThemeTemplate> All { get; } =
    [
        Make("SongCentred", ThemeKind.Song, "#000000", 4,
        [
            Text("text", ThemeBlockContent.Text, 120, 90, 1680, 790, 76, White, TextAlignment.Center, VerticalAlignment.Middle, shadow: true),
            Text("footer", ThemeBlockContent.Footer, 120, 980, 1680, 70, 26, Soft, TextAlignment.Center, VerticalAlignment.Bottom),
        ]),
        Make("SongTitled", ThemeKind.Song, Dark, 4,
        [
            Text("title", ThemeBlockContent.Title, 120, 60, 1680, 70, 40, Accent, TextAlignment.Left, VerticalAlignment.Middle, bold: true),
            Shape("line", 120, 140, 1680, 4, Accent),
            Text("text", ThemeBlockContent.Text, 120, 190, 1680, 720, 74, White, TextAlignment.Left, VerticalAlignment.Middle),
            Text("authors", ThemeBlockContent.Authors, 120, 960, 1680, 40, 26, Soft, TextAlignment.Left, VerticalAlignment.Middle),
            Text("copyright", ThemeBlockContent.Copyright, 120, 1004, 1680, 40, 22, Soft, TextAlignment.Left, VerticalAlignment.Middle),
        ]),
        Make("SongLowerBand", ThemeKind.Song, "#000000", 2,
        [
            Text("text", ThemeBlockContent.Text, 120, 760, 1680, 210, 60, White, TextAlignment.Center, VerticalAlignment.Middle) with
            {
                FillColor = "#B3000000", CornerRadius = 24, Padding = 24,
            },
            Text("footer", ThemeBlockContent.Footer, 120, 990, 1680, 50, 22, Soft, TextAlignment.Center, VerticalAlignment.Middle),
        ]),
        Make("BibleReferenceBelow", ThemeKind.Bible, "#000000", 6,
        [
            Text("text", ThemeBlockContent.Text, 140, 90, 1640, 760, 62, White, TextAlignment.Left, VerticalAlignment.Middle, shadow: true),
            Text("reference", ThemeBlockContent.Reference, 140, 900, 1640, 64, 42, Accent, TextAlignment.Right, VerticalAlignment.Middle, bold: true),
            Text("translation", ThemeBlockContent.Translation, 140, 968, 1640, 44, 26, Soft, TextAlignment.Right, VerticalAlignment.Middle),
        ]),
        Make("BibleReferenceAbove", ThemeKind.Bible, Dark, 6,
        [
            Shape("bar", 0, 0, 1920, 150, "#1D2A3A"),
            Text("reference", ThemeBlockContent.Reference, 140, 35, 1140, 80, 48, White, TextAlignment.Left, VerticalAlignment.Middle, bold: true),
            Text("translation", ThemeBlockContent.Translation, 1300, 35, 480, 80, 28, Soft, TextAlignment.Right, VerticalAlignment.Middle),
            Text("text", ThemeBlockContent.Text, 140, 210, 1640, 780, 62, White, TextAlignment.Left, VerticalAlignment.Top),
        ]),
        Make("BibleCard", ThemeKind.Bible, "#22303F", 5,
        [
            Shape("card", 200, 130, 1520, 820, "#F5F2EA") with { CornerRadius = 32 },
            Text("text", ThemeBlockContent.Text, 280, 190, 1360, 600, 56, "#1E2329", TextAlignment.Center, VerticalAlignment.Middle),
            Text("reference", ThemeBlockContent.Reference, 280, 820, 1360, 70, 38, "#7A4B1E", TextAlignment.Center, VerticalAlignment.Middle, bold: true),
        ]),
        Make("PresentationTitleText", ThemeKind.Presentation, Dark, 0,
        [
            Text("title", ThemeBlockContent.Title, 120, 80, 1680, 130, 80, White, TextAlignment.Left, VerticalAlignment.Middle, bold: true),
            Shape("line", 120, 226, 180, 8, Accent),
            Text("subtitle", ThemeBlockContent.Subtitle, 120, 250, 1680, 64, 40, Soft, TextAlignment.Left, VerticalAlignment.Middle),
            Text("text", ThemeBlockContent.Text, 120, 340, 1680, 600, 56, White, TextAlignment.Left, VerticalAlignment.Top),
            Text("number", ThemeBlockContent.SlideNumber, 1500, 990, 300, 44, 24, Soft, TextAlignment.Right, VerticalAlignment.Middle),
        ],
        [
            Text("title", ThemeBlockContent.Title, 160, 360, 1600, 220, 120, White, TextAlignment.Center, VerticalAlignment.Bottom, bold: true),
            Shape("line", 870, 610, 180, 8, Accent),
            Text("subtitle", ThemeBlockContent.Subtitle, 160, 645, 1600, 110, 52, Soft, TextAlignment.Center, VerticalAlignment.Top),
        ]),
        Make("PresentationPanel", ThemeKind.Presentation, "#F5F2EA", 0,
        [
            Shape("panel", 0, 0, 640, 1080, "#22303F"),
            Text("title", ThemeBlockContent.Title, 60, 120, 520, 560, 72, White, TextAlignment.Left, VerticalAlignment.Top, bold: true),
            Text("subtitle", ThemeBlockContent.Subtitle, 60, 700, 520, 240, 36, Soft, TextAlignment.Left, VerticalAlignment.Top),
            // The fill is the background of the slide, so it only shows on the stream, where the text needs it.
            Text("text", ThemeBlockContent.Text, 680, 80, 1180, 920, 54, "#1E2329", TextAlignment.Left, VerticalAlignment.Middle) with
            {
                FillColor = "#F5F2EA", CornerRadius = 24, Padding = 40,
            },
        ],
        [
            Shape("panel", 0, 0, 1920, 1080, "#22303F") with { AudienceOnly = true },
            Text("title", ThemeBlockContent.Title, 160, 340, 1600, 240, 120, White, TextAlignment.Center, VerticalAlignment.Bottom, bold: true, shadow: true),
            Text("subtitle", ThemeBlockContent.Subtitle, 160, 620, 1600, 120, 52, Soft, TextAlignment.Center, VerticalAlignment.Top, shadow: true),
        ]),
        new("General", ThemeKind.General, ThemeLayout.WithBlocks(Theme.Default, ThemeLayout.BlocksOf(Theme.Default))),
    ];

    /// <summary>The templates of one kind.</summary>
    public static IReadOnlyList<ThemeTemplate> For(ThemeKind kind) => [.. All.Where(t => t.Kind == kind)];

    /// <summary>A new block in the middle of the canvas, with a style that suits its content.</summary>
    public static ThemeBlock NewBlock(ThemeBlockContent content, TextStyle? like = null)
    {
        (double width, double height, double size) = content switch
        {
            ThemeBlockContent.Text => (1600.0, 600.0, 72.0),
            ThemeBlockContent.Title => (1600, 130, 80),
            ThemeBlockContent.Subtitle => (1600, 80, 44),
            ThemeBlockContent.Reference => (1200, 70, 42),
            ThemeBlockContent.SlideNumber => (300, 50, 26),
            ThemeBlockContent.FixedText => (800, 80, 44),
            ThemeBlockContent.Shape => (800, 300, 0),
            ThemeBlockContent.Picture => (480, 270, 0),
            _ => (1600, 60, 28),
        };
        var block = new ThemeBlock
        {
            Content = content,
            X = (ThemeLayout.CanvasWidth - width) / 2,
            Y = (ThemeLayout.CanvasHeight - height) / 2,
            Width = width,
            Height = height,
        };
        return content switch
        {
            ThemeBlockContent.Shape => block with { FillColor = "#80305070" },
            ThemeBlockContent.Picture => block,
            _ => block with
            {
                Style = (like ?? Theme.Default.Text) with { FontSize = size },
            },
        };
    }

    private static ThemeTemplate Make(string key, ThemeKind kind, string background, int maxLines, IReadOnlyList<ThemeBlock> blocks, IReadOnlyList<ThemeBlock>? title = null) =>
        new(key, kind, ThemeLayout.WithBlocks(
            Theme.Default with { Name = key, Kind = kind, BackgroundColor = background, MaxLinesPerSlide = maxLines }, blocks, title));

    private static ThemeBlock Shape(string id, double x, double y, double width, double height, string fill) =>
        new() { Id = id, Content = ThemeBlockContent.Shape, X = x, Y = y, Width = width, Height = height, FillColor = fill };

    private static ThemeBlock Text(string id, ThemeBlockContent content, double x, double y, double width, double height, double size, string color,
        TextAlignment align, VerticalAlignment vertical, bool bold = false, bool shadow = false) => new()
    {
        Id = id,
        Content = content,
        X = x,
        Y = y,
        Width = width,
        Height = height,
        VerticalAlignment = vertical,
        Style = new TextStyle("Inter", size, color, bold, false, align, shadow ? Shadow : null, null),
    };
}
