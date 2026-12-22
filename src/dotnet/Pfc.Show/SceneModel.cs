// SPDX-License-Identifier: GPL-3.0-only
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
    StageScene Stage);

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
        if (state.Live is { } live)
        {
            slide = new SlideScene(live.Label, live.Text, baseTheme.Text, baseTheme.VerticalAlignment, baseTheme.Margins,
                live.Slide.Footer, baseTheme.FooterStyle, live.Slide.ImagePath,
                baseTheme.Blocks is null || live.Slide.ImagePath is not null ? null : ThemeLayout.Resolve(baseTheme, live.Slide));
        }

        LowerThirdScene? lowerThird = state.LowerThird is { } lt
            ? new LowerThirdScene(lt.Title, lt.Subtitle, Scaled(baseTheme.Text, 0.6, true), Scaled(baseTheme.Text, 0.42, false))
            : null;
        AnnouncementScene? announcement = state.Announcement is { } an
            ? new AnnouncementScene(an.ImagePath, an.Text, baseTheme.Text)
            : null;
        OverlayScene? overlay = state.Logo ? new OverlayScene(true, options.LogoPath) : null;
        MessageScene? message = state.Message is { } m ? new MessageScene(m, Scaled(baseTheme.Text, 0.7, true)) : null;
        var stage = new StageScene(
            state.Live?.ItemTitle,
            state.Live?.Label,
            state.Live?.Text ?? string.Empty,
            state.Next?.Label,
            state.Next?.Text ?? string.Empty,
            state.StageMessage,
            options.StageShowsClock);

        return new SceneModel(state.Seq, state.Blank, background, slide, lowerThird, announcement, overlay, message, stage);
    }

    private static TextStyle Scaled(TextStyle style, double factor, bool bold) =>
        style with { FontSize = Math.Round(style.FontSize * factor), Bold = bold || style.Bold };
}
