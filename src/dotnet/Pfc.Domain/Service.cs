// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json.Serialization;

namespace Pfc.Domain;

/// <summary>Kind of a service item.</summary>
public enum ServiceItemKind { Song, BiblePassage, TextSlides, Image }

/// <summary>An item of a service playlist.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(SongItem), "song")]
[JsonDerivedType(typeof(BiblePassageItem), "bible")]
[JsonDerivedType(typeof(TextSlidesItem), "text")]
[JsonDerivedType(typeof(ImageItem), "image")]
public abstract record ServiceItem
{
    /// <summary>Unique id within the service (stable under reordering; used by remotes).</summary>
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>Optional theme override (theme id).</summary>
    public long? ThemeId { get; init; }

    /// <summary>The kind of item.</summary>
    [JsonIgnore]
    public abstract ServiceItemKind Kind { get; }
}

/// <summary>A song with an optional arrangement.</summary>
public sealed record SongItem(long SongId, string? Arrangement = null) : ServiceItem
{
    /// <inheritdoc />
    public override ServiceItemKind Kind => ServiceItemKind.Song;
}

/// <summary>A Bible passage in a translation.</summary>
public sealed record BiblePassageItem(string TranslationId, BibleReference Reference) : ServiceItem
{
    /// <inheritdoc />
    public override ServiceItemKind Kind => ServiceItemKind.BiblePassage;
}

/// <summary>Free text slides (welcome, announcements). Each entry of <see cref="Slides"/> is one slide.</summary>
public sealed record TextSlidesItem(string Title, IReadOnlyList<string> Slides) : ServiceItem
{
    /// <inheritdoc />
    public override ServiceItemKind Kind => ServiceItemKind.TextSlides;
}

/// <summary>A full-screen image.</summary>
public sealed record ImageItem(string Path, string? Title = null) : ServiceItem
{
    /// <inheritdoc />
    public override ServiceItemKind Kind => ServiceItemKind.Image;
}

/// <summary>A service (playlist).</summary>
public sealed record Service
{
    /// <summary>Database id; 0 when not stored.</summary>
    public long Id { get; init; }

    /// <summary>Name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Date of the service.</summary>
    public DateOnly Date { get; init; } = DateOnly.FromDateTime(DateTime.Today);

    /// <summary>Ordered items.</summary>
    public IReadOnlyList<ServiceItem> Items { get; init; } = [];
}

/// <summary>Role of a paired remote device.</summary>
public enum RemoteRole { Remote, Operator, StageViewer }

/// <summary>A paired remote device (the token itself is never stored, only its hash).</summary>
public sealed record RemoteDevice(
    string Id,
    string Name,
    RemoteRole Role,
    string TokenHash,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastSeenAt,
    DateTimeOffset? RevokedAt)
{
    /// <summary>True when the device may still connect.</summary>
    public bool IsActive => RevokedAt is null;
}

/// <summary>A CCLI usage record: a song went live in a service.</summary>
public sealed record SongUsage(long SongId, string Title, string? CcliNumber, long ServiceId, DateTimeOffset At);
