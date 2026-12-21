// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Import;

/// <summary>What <see cref="SongSelectImporter.ImportAsync"/> did.</summary>
/// <param name="SongId">Id of the song in the library.</param>
/// <param name="Created">True when a new song was added, false when an existing one was replaced.</param>
public sealed record SongSelectImportResult(long SongId, bool Created);

/// <summary>Stores a song read from a SongSelect download in the library.</summary>
public static class SongSelectImporter
{
    /// <summary>The song in the library that has the same CCLI song number (the one an import would replace), or null.</summary>
    public static async Task<long?> FindExistingAsync(LibraryDatabase db, Song song, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(song);
        if (string.IsNullOrWhiteSpace(song.CcliNumber))
        {
            return null;
        }

        long? bySource = await db.Songs.FindIdBySourceKeyAsync(SongSelectFile.SourceKeyFor(song.CcliNumber), cancellationToken).ConfigureAwait(false);
        if (bySource is not null)
        {
            return bySource;
        }

        IReadOnlyList<long> byNumber = await db.Songs.FindIdsByCcliNumberAsync(song.CcliNumber, cancellationToken).ConfigureAwait(false);
        return byNumber.Count > 0 ? byNumber[0] : null;
    }

    /// <summary>
    /// Adds the song, or replaces the text and credits of <paramref name="replaceSongId"/>. A replaced song keeps its id (so
    /// services keep pointing at it), its songbook, language and origin, and the arrangements that still fit the new sections.
    /// </summary>
    public static async Task<SongSelectImportResult> ImportAsync(LibraryDatabase db, Song song, long? replaceSongId = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(song);
        Song? existing = replaceSongId is { } id ? await db.Songs.GetAsync(id, cancellationToken).ConfigureAwait(false) : null;
        if (existing is null)
        {
            // Saving a song without id whose source key exists would silently update that song; a plain add gets no key then.
            bool keyTaken = song.SourceKey is not null
                && await db.Songs.FindIdBySourceKeyAsync(song.SourceKey, cancellationToken).ConfigureAwait(false) is not null;
            long newId = await db.Songs.SaveAsync(song with { Id = 0, SourceKey = keyTaken ? null : song.SourceKey }, cancellationToken).ConfigureAwait(false);
            return new SongSelectImportResult(newId, true);
        }

        var labels = new HashSet<string>(song.Sections.Select(s => s.Label), StringComparer.OrdinalIgnoreCase);
        Arrangement[] arrangements = existing.Arrangements.Where(a => a.SectionLabels.All(labels.Contains)).ToArray();
        string? defaultArrangement = arrangements.Any(a => string.Equals(a.Name, existing.DefaultArrangement, StringComparison.OrdinalIgnoreCase))
            ? existing.DefaultArrangement
            : null;
        Song merged = song with
        {
            Id = existing.Id,
            SourceKey = existing.SourceKey ?? song.SourceKey,
            Songbook = existing.Songbook,
            SongbookNumber = existing.SongbookNumber,
            Language = existing.Language,
            Authors = song.Authors.Count > 0 ? song.Authors : existing.Authors,
            Copyright = song.Copyright ?? existing.Copyright,
            Arrangements = arrangements,
            DefaultArrangement = defaultArrangement,
        };
        await db.Songs.SaveAsync(merged, cancellationToken).ConfigureAwait(false);
        return new SongSelectImportResult(existing.Id, false);
    }
}
