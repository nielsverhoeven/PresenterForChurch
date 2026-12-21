// SPDX-License-Identifier: MIT
namespace Pfc.Contracts;

/// <summary>One item of the service outline.</summary>
/// <param name="Id">Stable item id.</param>
/// <param name="Kind">One of <see cref="ItemKinds"/>.</param>
/// <param name="Title">Display title.</param>
/// <param name="SlideCount">Number of slides in the item.</param>
public sealed record ServiceItemInfo(string Id, string Kind, string Title, int SlideCount);

/// <summary>The service outline: an ordered list of items. Only sent in snapshots and <c>service.changed</c>.</summary>
public sealed record ServiceOutline(string Id, string Name, IReadOnlyList<ServiceItemInfo> Items);

/// <summary>A slide as text, for the slide list and the next-slide preview.</summary>
/// <param name="Index">Zero-based index within the item.</param>
/// <param name="Label">Short label, for example "V1" or "Chorus".</param>
/// <param name="Text">Plain slide text.</param>
public sealed record SlideInfo(int Index, string Label, string Text);

/// <summary>The slide that follows the live one; <see cref="ItemId"/> differs when it is in the next item.</summary>
public sealed record NextSlideInfo(string ItemId, int SlideIndex, string Label, string Text);

/// <summary>
/// Full live state. Every <c>event</c> carries the complete value (v0.1: no deltas), so a client that
/// applies the newest event is always correct.
/// </summary>
/// <param name="ItemId">Live item, or null when nothing is live.</param>
/// <param name="ItemTitle">Title of the live item.</param>
/// <param name="SlideIndex">Zero-based index of the live slide within the item.</param>
/// <param name="Label">Label of the live slide.</param>
/// <param name="Text">Text of the live slide.</param>
/// <param name="Next">The next slide, or null at the end of the service.</param>
/// <param name="Slides">All slides of the live (or selected) item as text.</param>
/// <param name="Blank">Output is blanked.</param>
/// <param name="Logo">Logo is shown.</param>
public sealed record LiveState(
    string? ItemId,
    string? ItemTitle,
    int SlideIndex,
    string? Label,
    string? Text,
    NextSlideInfo? Next,
    IReadOnlyList<SlideInfo> Slides,
    bool Blank,
    bool Logo);

/// <summary>A connected remote device.</summary>
public sealed record ConnectedClient(string DeviceName, string Role);
