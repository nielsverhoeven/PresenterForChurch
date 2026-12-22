// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Pfc.Domain;

namespace Pfc.Show;

/// <summary>Background layer.</summary>
public sealed record BackgroundScene(string Color, string? ImagePath);

/// <summary>
/// The slide layer. For image slides <see cref="ImagePath"/> is set and <see cref="Text"/> is empty. When <see cref="Blocks"/> is set
/// (themes made with blocks) the slide consists of those blocks, from back to front, instead of the text and the footer.
/// </summary>
public sealed record SlideScene(
    string Label,
    string Text,
    TextStyle Style,
    VerticalAlignment VerticalAlignment,
    Margins Margins,
    string? Footer,
    TextStyle FooterStyle,
    string? ImagePath,
    IReadOnlyList<SlideBlock>? Blocks = null);

/// <summary>Lower third layer.</summary>
public sealed record LowerThirdScene(string Title, string? Subtitle, TextStyle TitleStyle, TextStyle SubtitleStyle);

/// <summary>Announcement layer.</summary>
public sealed record AnnouncementScene(string? ImagePath, string? Text, TextStyle Style);

/// <summary>Overlay layer (logo).</summary>
public sealed record OverlayScene(bool LogoVisible, string? LogoPath);

/// <summary>Message layer.</summary>
public sealed record MessageScene(string Text, TextStyle Style);

/// <summary>Content of the stage output.</summary>
public sealed record StageScene(
    string? ItemTitle,
    string? CurrentLabel,
    string CurrentText,
    string? NextLabel,
    string NextText,
    string? Message,
    bool ShowClock);

/// <summary>Everything the engine needs to draw all outputs. The engine decides per output profile which parts it shows.</summary>
/// <param name="Seq">The <see cref="ShowState.Seq"/> this scene was built from.</param>
/// <param name="Blank">When true audience outputs show black; the other parts are still given so a fade back is possible.</param>
public sealed record SceneModel(
    long Seq,
    bool Blank,
    BackgroundScene Background,
    SlideScene? Slide,
    LowerThirdScene? LowerThird,
    AnnouncementScene? Announcement,
    OverlayScene? Overlay,
    MessageScene? Message,
    StageScene Stage)
{
    /// <summary>The slide layer of the stream output when it shows other lines than the audience; null = <see cref="Slide"/>.</summary>
    public SlideScene? StreamSlide { get; init; }
}

/// <summary>Settings of the scene builder.</summary>
/// <param name="LogoPath">Path of the logo image shown by the Logo overlay.</param>
/// <param name="StageShowsClock">Whether the stage output shows the clock.</param>
public sealed record SceneOptions(string? LogoPath = null, bool StageShowsClock = true);

/// <summary>Pure function from <see cref="ShowState"/> and themes to a <see cref="SceneModel"/>.</summary>
public static class SceneBuilder
{
    /// <summary>Builds the scene.</summary>
    /// <param name="state">The show state.</param>
    /// <param name="themes">Resolves a theme id (null = default theme).</param>
    /// <param name="options">Scene options.</param>
    public static SceneModel Build(ShowState state, Func<long?, Theme> themes, SceneOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(themes);
        options ??= new SceneOptions();
        // The theme snapshotted when the slide went live (edits and deletes do not change what is live); the resolver
        // only serves before anything went live and for controllers without a theme resolver.
        Theme baseTheme = state.LiveTheme ?? themes(state.Live is { } l0 ? l0.ThemeId : state.LiveThemeId);

        SlideScene? slide = null;
        BackgroundScene background = new(baseTheme.BackgroundColor, baseTheme.BackgroundImagePath);
        SlideScene? streamSlide = null;
        if (state.Live is { } live)
        {
            SlideOutputs? views = live.Slide.Views;
            slide = SlideLayer(live, views?.Audience, baseTheme);
            if (views is not null && (views.Stream.Text != views.Audience.Text || (baseTheme.Blocks is not null && views.Stream.Number != views.Audience.Number)))
            {
                streamSlide = SlideLayer(live, views.Stream, baseTheme);
            }
        }

        // While the stage keeps its text during the next click, "next" on the stage is what comes after that text.
        SlideRef? stageNext = state.StageNext ?? (state.Live?.Slide.Views?.Stage.StepsLeft > 0 ? null : state.Next);

        TextStyle overlay = OverlayText(baseTheme);
        LowerThirdScene? lowerThird = state.LowerThird is { } lt
            ? new LowerThirdScene(lt.Title, lt.Subtitle, Scaled(overlay, 0.6, true), Scaled(overlay, 0.42, false))
            : null;
        AnnouncementScene? announcement = state.Announcement is { } an
            ? new AnnouncementScene(an.ImagePath, an.Text, overlay)
            : null;
        OverlayScene? logo = state.Logo ? new OverlayScene(true, options.LogoPath) : null;
        MessageScene? message = state.Message is { } m ? new MessageScene(m, Scaled(overlay, 0.7, true)) : null;
        var stage = new StageScene(
            state.Live?.ItemTitle,
            state.Live?.Label,
            StageText(state.Live),
            stageNext?.Label,
            StageText(stageNext),
            state.StageMessage,
            options.StageShowsClock);

        return new SceneModel(state.Seq, state.Blank, background, slide, lowerThird, announcement, logo, message, stage) { StreamSlide = streamSlide };
    }

    /// <summary>
    /// The style of the texts over the slide. They are on a dark band, on black or on the camera picture, so dark text that a theme
    /// with blocks has on a light panel becomes white there.
    /// </summary>
    private static TextStyle OverlayText(Theme theme) =>
        theme.Blocks is not null && IsDark(theme.Text.Color) ? theme.Text with { Color = "#FFFFFF", Outline = null } : theme.Text;

    private static bool IsDark(string color)
    {
        // #RRGGBB or #AARRGGBB; anything else is left as it is.
        if (color.Length is not (7 or 9) || !int.TryParse(color.AsSpan(color.Length - 6), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb))
        {
            return false;
        }

        return (0.299 * (rgb >> 16)) + (0.587 * ((rgb >> 8) & 255)) + (0.114 * (rgb & 255)) < 140;
    }

    /// <summary>The slide layer of one output: the live slide with the lines (and the slide number) of that output.</summary>
    private static SlideScene SlideLayer(SlideRef live, OutputView? view, Theme theme)
    {
        Slide slide = view is null
            ? live.Slide
            : live.Slide with { Text = view.Text, Fields = (live.Slide.Fields ?? new SlideFields()) with { Number = view.Number, Count = view.Count } };
        return new SlideScene(live.Label, view?.Text ?? live.Text, theme.Text, theme.VerticalAlignment, theme.Margins, slide.Footer, theme.FooterStyle, slide.ImagePath,
            theme.Blocks is null || slide.ImagePath is not null ? null : ThemeLayout.Resolve(theme, slide));
    }

    private static string StageText(SlideRef? slide) => slide?.Slide.Views?.Stage.Text ?? slide?.Text ?? string.Empty;

    private static TextStyle Scaled(TextStyle style, double factor, bool bold) =>
        style with { FontSize = Math.Round(style.FontSize * factor), Bold = bold || style.Bold };
}
