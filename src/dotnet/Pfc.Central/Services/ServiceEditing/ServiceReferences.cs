// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Contracts;
using Pfc.Domain;

namespace Pfc.Central.Services;

/// <summary>A media item a service or theme points to.</summary>
public sealed record MediaRef(Guid Id, MediaPayload Payload, string? BlobHash);

/// <summary>A Bible on the server.</summary>
public sealed record BibleRef(Guid Id, BiblePayload Payload, string? BlobHash);

/// <summary>What services point to, as far as it exists on the server. Deleted and unknown items are not in here.</summary>
public sealed class ServiceReferences
{
    private const int All = 10_000;

    public IReadOnlyDictionary<Guid, SongPayload> Songs { get; init; } = new Dictionary<Guid, SongPayload>();

    public IReadOnlyDictionary<Guid, ThemePayload> Themes { get; init; } = new Dictionary<Guid, ThemePayload>();

    public IReadOnlyDictionary<Guid, MediaRef> Media { get; init; } = new Dictionary<Guid, MediaRef>();

    /// <summary>By translation id, without regard to case.</summary>
    public IReadOnlyDictionary<string, BibleRef> Bibles { get; init; } = new Dictionary<string, BibleRef>(StringComparer.OrdinalIgnoreCase);

    public static async Task<ServiceReferences> LoadAsync(
        LibraryStore store, IReadOnlyCollection<ServicePayload> services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(services);
        var themes = new Dictionary<Guid, ThemePayload>();
        foreach (LibraryEntry e in (await store.ListAsync(ItemKinds.Theme, pageSize: All, cancellationToken: cancellationToken)).Items)
        {
            if (e.Payload<ThemePayload>() is { Theme: not null } theme)
            {
                themes[e.Id] = theme;
            }
        }

        var bibles = new Dictionary<string, BibleRef>(StringComparer.OrdinalIgnoreCase);
        foreach (LibraryEntry e in (await store.ListAsync(ItemKinds.Bible, pageSize: All, cancellationToken: cancellationToken)).Items)
        {
            if (e.Payload<BiblePayload>() is { } bible)
            {
                bibles.TryAdd(bible.TranslationId, new BibleRef(e.Id, bible, e.BlobHash));
            }
        }

        IEnumerable<Guid> wanted = services.SelectMany(s => s.Entries)
            .SelectMany(e => new[] { e.SongId, e.MediaId })
            .Concat(themes.Values.Select(t => t.BackgroundMediaId))
            .Concat(themes.Values.SelectMany(t => ThemeLayout.AllBlocks(t.Theme)).Select(b => b.MediaId))
            .OfType<Guid>();
        var songs = new Dictionary<Guid, SongPayload>();
        var media = new Dictionary<Guid, MediaRef>();
        foreach (LibraryEntry e in await store.GetManyAsync(wanted, cancellationToken))
        {
            if (e.Deleted)
            {
                continue;
            }

            if (e.Kind == ItemKinds.Song && e.Payload<SongPayload>() is { } song)
            {
                songs[e.Id] = song;
            }
            else if (e.Kind == ItemKinds.Media && e.Payload<MediaPayload>() is { } file)
            {
                media[e.Id] = new MediaRef(e.Id, file, e.BlobHash);
            }
        }

        return new ServiceReferences { Songs = songs, Themes = themes, Media = media, Bibles = bibles };
    }
}
