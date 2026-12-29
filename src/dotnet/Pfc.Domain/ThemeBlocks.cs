// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json.Serialization;

namespace Pfc.Domain;

/// <summary>What a theme is made for. A general theme fits everything.</summary>
public enum ThemeKind { General, Song, Bible, Presentation }

/// <summary>What a block of a theme shows. Apart from the last three, the content comes from the slide.</summary>
public enum ThemeBlockContent
{
    /// <summary>The main text: lyrics, Bible text or the text of a presentation slide.</summary>
    Text,

    /// <summary>Song title, or the title of a presentation slide.</summary>
    Title,

    /// <summary>Subtitle of a presentation slide.</summary>
    Subtitle,

    /// <summary>Authors of the song.</summary>
    Authors,

    /// <summary>Copyright line and CCLI numbers of the song.</summary>
    Copyright,

    /// <summary>The whole footer line: title, authors and copyright of a song, or reference and translation of a passage.</summary>
    Footer,

    /// <summary>Bible reference.</summary>
    Reference,

    /// <summary>Name of the Bible translation.</summary>
    Translation,

    /// <summary>Slide number and number of slides.</summary>
    SlideNumber,

    /// <summary>The same text on every slide (<see cref="ThemeBlock.FixedText"/>).</summary>
    FixedText,

    /// <summary>A coloured rectangle.</summary>
    Shape,

    /// <summary>A picture (<see cref="ThemeBlock.ImagePath"/>).</summary>
    Picture,
}

/// <summary>How a picture fills its block.</summary>
public enum PictureFit { Contain, Cover, Stretch }

/// <summary>
/// One movable block of a theme. Position and sizes are pixels on the 1920×1080 reference canvas, colours #RRGGBB or #AARRGGBB.
/// Every block can have a fill and a border; the text or the picture is drawn on top of them.
/// </summary>
public sealed record ThemeBlock
{
    /// <summary>Id, unique within the theme.</summary>
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];

    /// <summary>What the block shows.</summary>
    public ThemeBlockContent Content { get; init; }

    /// <summary>Left edge.</summary>
    public double X { get; init; }

    /// <summary>Top edge.</summary>
    public double Y { get; init; }

    /// <summary>Width.</summary>
    public double Width { get; init; }

    /// <summary>Height.</summary>
    public double Height { get; init; }

    /// <summary>Style of the text; null for shapes and pictures.</summary>
    public TextStyle? Style { get; init; }

    /// <summary>Vertical placement of the text in the block.</summary>
    public VerticalAlignment VerticalAlignment { get; init; } = VerticalAlignment.Middle;

    /// <summary>Line height as a multiple of the font size.</summary>
    public double LineSpacing { get; init; } = 1.2;

    /// <summary>Makes the text smaller when it does not fit.</summary>
    public bool ShrinkToFit { get; init; } = true;

    /// <summary>Shows the text in capitals.</summary>
    public bool Uppercase { get; init; }

    /// <summary>Space between the edge of the block and its text.</summary>
    public double Padding { get; init; }

    /// <summary>The text of a <see cref="ThemeBlockContent.FixedText"/> block.</summary>
    public string? FixedText { get; init; }

    /// <summary>Colour behind the content; null = none.</summary>
    public string? FillColor { get; init; }

    /// <summary>Colour of the border.</summary>
    public string? BorderColor { get; init; }

    /// <summary>Width of the border, drawn inside the edge; 0 = none.</summary>
    public double BorderWidth { get; init; }

    /// <summary>Radius of the corners.</summary>
    public double CornerRadius { get; init; }

    /// <summary>Opacity of the whole block, 0 to 1.</summary>
    public double Opacity { get; init; } = 1;

    /// <summary>File of a <see cref="ThemeBlockContent.Picture"/> block on this computer. It does not travel; <see cref="MediaId"/> does.</summary>
    public string? ImagePath { get; init; }

    /// <summary>
    /// The picture of a <see cref="ThemeBlockContent.Picture"/> block in the central library. Not written when there is none, so that
    /// themes without such a picture keep their content hash.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? MediaId { get; init; }

    /// <summary>How the picture fills the block.</summary>
    public PictureFit PictureFit { get; init; }

    /// <summary>The block is kept but not shown.</summary>
    public bool Hidden { get; init; }

    /// <summary>The block cannot be moved with the mouse.</summary>
    public bool Locked { get; init; }

    /// <summary>Shown on the audience screens only, not on the transparent output for the stream.</summary>
    public bool AudienceOnly { get; init; }

    /// <summary>True when the block shows text.</summary>
    [JsonIgnore]
    public bool IsText => Content is not (ThemeBlockContent.Shape or ThemeBlockContent.Picture);
}

/// <summary>A block with the text it shows on one slide.</summary>
public sealed record SlideBlock(ThemeBlock Block, string? Text);

/// <summary>Pure functions between themes, their blocks and slides.</summary>
public static class ThemeLayout
{
    /// <summary>Width of the reference canvas.</summary>
    public const double CanvasWidth = 1920;

    /// <summary>Height of the reference canvas.</summary>
    public const double CanvasHeight = 1080;

    /// <summary>Smallest width and height of a block.</summary>
    public const double MinimumSize = 4;

    /// <summary>Most blocks one layout may have.</summary>
    public const int MaxBlocks = 50;

    /// <summary>Average width of a letter as a part of the font size.</summary>
    private const double LetterWidth = 0.545;

    /// <summary>The kind of theme that belongs to a kind of service item.</summary>
    public static ThemeKind KindFor(ServiceItemKind item) => item switch
    {
        ServiceItemKind.Song => ThemeKind.Song,
        ServiceItemKind.BiblePassage => ThemeKind.Bible,
        ServiceItemKind.TextSlides => ThemeKind.Presentation,
        _ => ThemeKind.General,
    };

    /// <summary>What a block can show in a theme of this kind, in the order in which an editor offers it.</summary>
    public static IReadOnlyList<ThemeBlockContent> ContentsFor(ThemeKind kind) => kind switch
    {
        ThemeKind.Song =>
        [
            ThemeBlockContent.Text, ThemeBlockContent.Title, ThemeBlockContent.Authors, ThemeBlockContent.Copyright, ThemeBlockContent.Footer,
            ThemeBlockContent.SlideNumber, ThemeBlockContent.FixedText, ThemeBlockContent.Shape, ThemeBlockContent.Picture,
        ],
        ThemeKind.Bible =>
        [
            ThemeBlockContent.Text, ThemeBlockContent.Reference, ThemeBlockContent.Translation, ThemeBlockContent.Footer,
            ThemeBlockContent.SlideNumber, ThemeBlockContent.FixedText, ThemeBlockContent.Shape, ThemeBlockContent.Picture,
        ],
        ThemeKind.Presentation =>
        [
            ThemeBlockContent.Text, ThemeBlockContent.Title, ThemeBlockContent.Subtitle,
            ThemeBlockContent.SlideNumber, ThemeBlockContent.FixedText, ThemeBlockContent.Shape, ThemeBlockContent.Picture,
        ],
        _ => Enum.GetValues<ThemeBlockContent>(),
    };

    /// <summary>The blocks of a theme; for a theme without blocks they are made from its text area and footer.</summary>
    public static IReadOnlyList<ThemeBlock> BlocksOf(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (theme.Blocks is { } blocks)
        {
            return blocks;
        }

        Margins m = theme.Margins;
        double width = Math.Max(MinimumSize, CanvasWidth - m.Left - m.Right);
        var text = new ThemeBlock
        {
            Id = "text",
            Content = ThemeBlockContent.Text,
            X = m.Left,
            Y = m.Top,
            Width = width,
            Height = Math.Max(MinimumSize, CanvasHeight - m.Top - m.Bottom),
            Style = theme.Text,
            VerticalAlignment = theme.VerticalAlignment,
        };
        if (!theme.FooterEnabled)
        {
            return [text];
        }

        double footerHeight = Math.Round(theme.FooterStyle.FontSize * 2.6);
        return
        [
            text,
            new ThemeBlock
            {
                Id = "footer",
                Content = ThemeBlockContent.Footer,
                X = m.Left,
                Y = Math.Max(0, CanvasHeight - 24 - footerHeight),
                Width = width,
                Height = footerHeight,
                Style = theme.FooterStyle,
                VerticalAlignment = VerticalAlignment.Bottom,
            },
        ];
    }

    /// <summary>
    /// The theme with these blocks. The properties from before the block editor follow the main text and the footer block, for the
    /// other layers that use the style of the theme, for the division of Bible text and for older versions of the application.
    /// </summary>
    public static Theme WithBlocks(Theme theme, IReadOnlyList<ThemeBlock> blocks, IReadOnlyList<ThemeBlock>? titleBlocks = null)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(blocks);
        ThemeBlock[] shown = [.. blocks.Concat(titleBlocks ?? []).Where(b => !b.Hidden)];
        ThemeBlock? footer = shown.FirstOrDefault(b => b.Content == ThemeBlockContent.Footer);
        Theme result = theme with
        {
            Blocks = blocks,
            TitleBlocks = titleBlocks,
            FooterEnabled = footer is not null,
            FooterStyle = footer?.Style ?? theme.FooterStyle,
        };
        if (blocks.FirstOrDefault(b => b.Content == ThemeBlockContent.Text) is not { Style: { } style } text)
        {
            return result;
        }

        return result with
        {
            Text = style,
            VerticalAlignment = text.VerticalAlignment,
            Margins = new Margins(
                Math.Clamp(text.X, 0, CanvasWidth / 2 - 1), Math.Clamp(text.Y, 0, CanvasHeight / 2 - 1),
                Math.Clamp(CanvasWidth - text.X - text.Width, 0, CanvasWidth / 2 - 1), Math.Clamp(CanvasHeight - text.Y - text.Height, 0, CanvasHeight / 2 - 1)),
            ApproxCharsPerLine = (int)Math.Clamp((text.Width - (2 * text.Padding)) / (Math.Max(1, style.FontSize) * LetterWidth), 10, 200),
        };
    }

    /// <summary>True when the slide uses the title layout: a title without text, in a theme that has such a layout.</summary>
    public static bool UsesTitleLayout(Theme theme, Slide slide)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(slide);
        return theme.TitleBlocks is { Count: > 0 } && slide.Fields is { Title: not null, Body: "" };
    }

    /// <summary>
    /// The blocks of one slide with their text, from back to front. Hidden blocks and text blocks for which the slide has no content
    /// are left out, with their fill. A title or subtitle without a block of its own stays in the main text, so nothing gets lost.
    /// </summary>
    public static IReadOnlyList<SlideBlock> Resolve(Theme theme, Slide slide)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(slide);
        IReadOnlyList<ThemeBlock> layout = UsesTitleLayout(theme, slide) ? theme.TitleBlocks! : BlocksOf(theme);
        bool Has(ThemeBlockContent content) => layout.Any(b => b.Content == content && !b.Hidden);
        string main = MainText(slide, Has(ThemeBlockContent.Title), Has(ThemeBlockContent.Subtitle));
        SlideFields? f = slide.Fields;

        var result = new List<SlideBlock>(layout.Count);
        foreach (ThemeBlock block in layout)
        {
            if (block.Hidden)
            {
                continue;
            }

            string? text = block.Content switch
            {
                ThemeBlockContent.Text => main,
                ThemeBlockContent.Title => f?.Title,
                ThemeBlockContent.Subtitle => f?.Subtitle,
                ThemeBlockContent.Authors => f?.Authors,
                ThemeBlockContent.Copyright => f?.Copyright,
                ThemeBlockContent.Footer => slide.Footer,
                ThemeBlockContent.Reference => f?.Reference,
                ThemeBlockContent.Translation => f?.Translation,
                ThemeBlockContent.SlideNumber => f is { Number: > 0 } ? $"{f.Number} / {f.Count}" : null,
                ThemeBlockContent.FixedText => block.FixedText,
                _ => null,
            };
            if (block.IsText && string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            result.Add(new SlideBlock(block, block.Uppercase ? text?.ToUpperInvariant() : text));
        }

        return result;
    }

    /// <summary>The theme with the pictures of its blocks replaced by <paramref name="path"/>, called with each block (null = no picture).</summary>
    public static Theme MapPictures(Theme theme, Func<ThemeBlock, string?> path)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(path);
        return MapBlocks(theme, b => b.Content == ThemeBlockContent.Picture || b.ImagePath is not null ? b with { ImagePath = path(b) } : b);
    }

    /// <summary>The theme with every block of both layouts replaced; the same theme when no block changed.</summary>
    public static Theme MapBlocks(Theme theme, Func<ThemeBlock, ThemeBlock> change)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(change);
        IReadOnlyList<ThemeBlock>? Map(IReadOnlyList<ThemeBlock>? blocks)
        {
            ThemeBlock[]? changed = blocks?.Select(change).ToArray();
            return changed is null || changed.SequenceEqual(blocks!) ? blocks : changed;
        }

        IReadOnlyList<ThemeBlock>? main = Map(theme.Blocks);
        IReadOnlyList<ThemeBlock>? title = Map(theme.TitleBlocks);
        return ReferenceEquals(main, theme.Blocks) && ReferenceEquals(title, theme.TitleBlocks) ? theme : theme with { Blocks = main, TitleBlocks = title };
    }

    /// <summary>All blocks of both layouts.</summary>
    public static IEnumerable<ThemeBlock> AllBlocks(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return (theme.Blocks ?? []).Concat(theme.TitleBlocks ?? []);
    }

    /// <summary>True when the blocks can be drawn: nothing missing, every id once and all numbers within bounds. For themes that come from outside.</summary>
    public static bool AreValid(IReadOnlyList<ThemeBlock>? blocks) =>
        blocks is null || (blocks.Count <= MaxBlocks && blocks.All(IsValid) && blocks.DistinctBy(b => b.Id).Count() == blocks.Count);

    private static bool IsValid(ThemeBlock? b) =>
        b is { Id: not null } && Enum.IsDefined(b.Content) && Enum.IsDefined(b.VerticalAlignment) && Enum.IsDefined(b.PictureFit)
        && Within(b.X, -2 * CanvasWidth, 2 * CanvasWidth) && Within(b.Y, -2 * CanvasHeight, 2 * CanvasHeight)
        && Within(b.Width, 1, 2 * CanvasWidth) && Within(b.Height, 1, 2 * CanvasHeight)
        && Within(b.LineSpacing, 0.5, 4) && Within(b.Padding, 0, 1000) && Within(b.BorderWidth, 0, 1000) && Within(b.CornerRadius, 0, 2000)
        && Within(b.Opacity, 0, 1)
        && (!b.IsText || b.Style is { FontFamily: not null, Color: not null })
        && (b.Style is null || Within(b.Style.FontSize, 1, 1000));

    private static bool Within(double value, double low, double high) => value >= low && value <= high;

    private static string MainText(Slide slide, bool titlePlaced, bool subtitlePlaced)
    {
        if (slide.Fields is not { Body: { } body } f)
        {
            return slide.Text;
        }

        string?[] parts = [titlePlaced ? null : f.Title, subtitlePlaced ? null : f.Subtitle, body];
        return string.Join('\n', parts.Where(p => !string.IsNullOrEmpty(p)));
    }
}
