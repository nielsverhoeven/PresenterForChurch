// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;

namespace Pfc.Show;

/// <summary>A slide with the context it is shown in. The slide content is a copy, so it is independent of later edits of the service.</summary>
public sealed record SlideRef(string ItemId, string ItemTitle, ServiceItemKind Kind, int Index, int Count, Slide Slide, long? ThemeId)
{
    /// <summary>Slide label (V1, R, ...).</summary>
    public string Label => Slide.Label;

    /// <summary>Slide text.</summary>
    public string Text => Slide.Text;
}

/// <summary>An item of the service outline.</summary>
public sealed record OutlineItem(string ItemId, ServiceItemKind Kind, string Title, int SlideCount, IReadOnlyList<string> SlideLabels, string? Problem);

/// <summary>The service as the remote and the grid see it.</summary>
public sealed record ServiceOutline(long ServiceId, string Name, IReadOnlyList<OutlineItem> Items);

/// <summary>A lower third.</summary>
public sealed record LowerThirdContent(string Title, string? Subtitle);

/// <summary>An announcement.</summary>
public sealed record AnnouncementContent(string? ImagePath, string? Text);

/// <summary>Immutable snapshot of everything that is live. <see cref="Seq"/> increases with every change.</summary>
public sealed record ShowState
{
    /// <summary>Monotonic sequence number; bumps on every state change.</summary>
    public long Seq { get; init; }

    /// <summary>The loaded service, or null.</summary>
    public ServiceOutline? Service { get; init; }

    /// <summary>The item selected in the grid (not necessarily live).</summary>
    public string? SelectedItemId { get; init; }

    /// <summary>The live slide, or null when the slide layer is clear.</summary>
    public SlideRef? Live { get; init; }

    /// <summary>
    /// The theme as it was when the last slide went live (a copy). Editing or deleting the theme in the library does not
    /// change it; it survives Clear text (so the background stays) and is reset by Clear All. Null until a slide went
    /// live, or when the controller has no theme resolver.
    /// </summary>
    public Theme? LiveTheme { get; init; }

    /// <summary>The theme id of the last slide that went live (null = default theme); kept by Clear text, reset by Clear All. Used when there is no <see cref="LiveTheme"/> snapshot.</summary>
    public long? LiveThemeId { get; init; }

    /// <summary>The slide that <see cref="SlideNext"/> would put live, or null.</summary>
    public SlideRef? Next { get; init; }

    /// <summary>
    /// The first slide after the text that the stage shows now. It is not always <see cref="Next"/>: when the stage shows more
    /// lines than another output, the next click can still be inside the text that is on the stage. Null when nothing is live
    /// or nothing follows.
    /// </summary>
    public SlideRef? StageNext { get; init; }

    /// <summary>The preview slide (preview mode), or null.</summary>
    public SlideRef? Preview { get; init; }

    /// <summary>Output blank (black on audience outputs).</summary>
    public bool Blank { get; init; }

    /// <summary>Logo overlay on.</summary>
    public bool Logo { get; init; }

    /// <summary>Lower third layer.</summary>
    public LowerThirdContent? LowerThird { get; init; }

    /// <summary>Announcement layer.</summary>
    public AnnouncementContent? Announcement { get; init; }

    /// <summary>Message layer (over everything).</summary>
    public string? Message { get; init; }

    /// <summary>Message shown on the stage output.</summary>
    public string? StageMessage { get; init; }

    /// <summary>True when next/prev stop at item boundaries.</summary>
    public bool StopAtEndOfItem { get; init; }

    /// <summary>Who caused the last change.</summary>
    public CommandOrigin LastOrigin { get; init; }
}
