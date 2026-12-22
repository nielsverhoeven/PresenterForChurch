// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Contracts;
using Pfc.Domain;
using Pfc.Import;

namespace Pfc.Central.Services;

/// <summary>What an import of one song did.</summary>
public enum SongSelectImportStatus
{
    /// <summary>The library had no song with this CCLI song number; the song was added.</summary>
    Added,

    /// <summary>The song with the same CCLI song number got the new text and credits.</summary>
    Updated,

    /// <summary>The song with the same CCLI song number already has exactly this content.</summary>
    Unchanged,
}

/// <summary>Result of an import of one song.</summary>
public sealed record SongSelectImportOutcome(SongSelectImportStatus Status, LibraryEntry Item);

/// <summary>
/// Puts songs that were read from a SongSelect download (<see cref="SongSelectFile"/>) into the central library. Reading the
/// file and the rule for a song that exists already (<see cref="SongSelectMerge"/>) are shared with the desktop application.
/// This server never contacts SongSelect: a signed-in user downloads the file in their own browser and uploads it here.
/// </summary>
public sealed class SongSelectImportService(LibraryStore store) : IDisposable
{
    private const int PageSize = 100;

    // One import at a time, so that two people who import the same new song do not both add it.
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    public void Dispose() => _oneAtATime.Dispose();

    /// <summary>The song in the library with this CCLI song number, or null. Deleted songs do not count.</summary>
    public async Task<LibraryEntry?> FindByCcliNumberAsync(string? ccliNumber, CancellationToken cancellationToken = default)
    {
        string number = ccliNumber?.Trim() ?? string.Empty;
        if (number.Length == 0)
        {
            return null;
        }

        // The search text holds the number, but also songbook numbers and words of the title: compare the field itself.
        for (int page = 0; ; page++)
        {
            PagedList<LibraryEntry> found = await store.ListAsync(ItemKinds.Song, number, page, PageSize, cancellationToken: cancellationToken);
            LibraryEntry? match = found.Items.FirstOrDefault(e => string.Equals(e.Payload<SongPayload>()?.CcliNumber?.Trim(), number, StringComparison.Ordinal));
            if (match is not null || (page + 1) * PageSize >= found.Total)
            {
                return match;
            }
        }
    }

    /// <summary>
    /// Adds the song, or gives the song with the same CCLI song number the new text and credits; that song keeps its id (so
    /// services keep pointing at it), its songbook and language, and the arrangements that still fit.
    /// </summary>
    public async Task<SongSelectImportOutcome> ImportAsync(Song song, string actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(song);
        await _oneAtATime.WaitAsync(cancellationToken);
        try
        {
            return await ImportCoreAsync(song, actor, cancellationToken);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private async Task<SongSelectImportOutcome> ImportCoreAsync(Song song, string actor, CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            LibraryEntry? existing = await FindByCcliNumberAsync(song.CcliNumber, cancellationToken);
            SongPayload? stored = existing?.Payload<SongPayload>();
            if (existing is null || stored is null)
            {
                UpsertResult added = await store.UpsertAsync(ItemKinds.Song, null, SongPayload.From(song), null, actor, cancellationToken: cancellationToken);
                return new SongSelectImportOutcome(SongSelectImportStatus.Added, added.Item!);
            }

            SongPayload merged = SongPayload.From(SongSelectMerge.Into(stored.ToSong(), song));
            UpsertResult saved = await store.UpsertAsync(ItemKinds.Song, existing.Id, merged, null, actor, existing.Revision, cancellationToken);
            switch (saved.Status)
            {
                case UpsertStatus.Saved:
                    return new SongSelectImportOutcome(SongSelectImportStatus.Updated, saved.Item!);
                case UpsertStatus.Unchanged:
                    return new SongSelectImportOutcome(SongSelectImportStatus.Unchanged, saved.Item ?? existing);
                default:
                    // Someone changed or removed the song in between: look again, a few times at most.
                    if (attempt >= 3)
                    {
                        throw new CentralException(ErrorCodes.BadRequest, "The song was changed by someone else during the import. Try again.");
                    }

                    break;
            }
        }
    }
}
