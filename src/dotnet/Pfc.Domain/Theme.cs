// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json.Serialization;

namespace Pfc.Domain;

/// <summary>Horizontal text alignment.</summary>
public enum TextAlignment { Left, Center, Right }

/// <summary>Vertical placement of the text block.</summary>
public enum VerticalAlignment { Top, Middle, Bottom }

/// <summary>Drop shadow of text.</summary>
public sealed record TextShadow(double OffsetX, double OffsetY, double Blur, string Color);

/// <summary>Text outline.</summary>
public sealed record TextOutline(double Width, string Color);

/// <summary>Margins in pixels on the 1920×1080 reference canvas.</summary>
public sealed record Margins(double Left, double Top, double Right, double Bottom);

/// <summary>Styling of one block of text. Sizes are pixels on the 1920×1080 reference canvas.</summary>
public sealed record TextStyle(
    string FontFamily,
    double FontSize,
    string Color,
    bool Bold,
    bool Italic,
    TextAlignment Alignment,
    TextShadow? Shadow,
    TextOutline? Outline);

/// <summary>A theme: how slides look. Colours are #RRGGBB or #AARRGGBB.</summary>
public sealed record Theme
{
    /// <summary>Database id; 0 when not stored.</summary>
    public long Id { get; init; }

    /// <summary>Display name.</summary>
    public string Name { get; init; } = "Default";

    /// <summary>Style of the main text.</summary>
    public TextStyle Text { get; init; } = new("Inter", 72, "#FFFFFF", false, false, TextAlignment.Center,
        new TextShadow(2, 2, 6, "#CC000000"), null);

    /// <summary>Vertical placement of the main text.</summary>
    public VerticalAlignment VerticalAlignment { get; init; } = VerticalAlignment.Middle;

    /// <summary>Margins around the text area.</summary>
    public Margins Margins { get; init; } = new(96, 72, 96, 140);

    /// <summary>Background colour.</summary>
    public string BackgroundColor { get; init; } = "#000000";

    /// <summary>Optional background image path.</summary>
    public string? BackgroundImagePath { get; init; }

    /// <summary>Maximum lyric lines per slide; 0 or less = unlimited.</summary>
    public int MaxLinesPerSlide { get; init; } = 4;

    /// <summary>Approximate characters per line, used to estimate the height of Bible verses.</summary>
    public int ApproxCharsPerLine { get; init; } = 44;

    /// <summary>Whether the footer (copyright/CCLI or Bible reference) is shown.</summary>
    public bool FooterEnabled { get; init; } = true;

    /// <summary>Style of the footer.</summary>
    public TextStyle FooterStyle { get; init; } = new("Inter", 28, "#B3FFFFFF", false, false, TextAlignment.Center, null, null);

    /// <summary>What the theme is made for. Not written when it is <see cref="ThemeKind.General"/>, so that older themes keep their content hash.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ThemeKind Kind { get; init; }

    /// <summary>
    /// The blocks of a slide, from back to front. Null = a theme from before the block editor: <see cref="Text"/>,
    /// <see cref="Margins"/>, <see cref="VerticalAlignment"/> and the footer describe the slide. Change blocks through
    /// <see cref="ThemeLayout.WithBlocks"/>, which keeps those properties in step.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ThemeBlock>? Blocks { get; init; }

    /// <summary>The blocks of a title slide (a presentation slide with a title and no text); null = title slides use <see cref="Blocks"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ThemeBlock>? TitleBlocks { get; init; }

    /// <summary>Bible text without verse numbers.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HideVerseNumbers { get; init; }

    /// <summary>Bible verses run on in one paragraph instead of each starting on a new line.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RunOnVerses { get; init; }

    /// <summary>The built-in dark default theme.</summary>
    public static Theme Default { get; } = new();
}
