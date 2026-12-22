// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pfc.Central.Contracts;
using Pfc.Central.Persistence;

namespace Pfc.Central.Services;

/// <summary>A snapshot of one item.</summary>
public sealed record LibraryEntry(
    Guid Id, string Kind, string Name, long Revision, bool Deleted, string ContentHash, string? BlobHash,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, string UpdatedBy, string PayloadJson)
{
    /// <summary>The typed payload; null for a deleted item or another shape.</summary>
    public T? Payload<T>()
        where T : class
    {
        if (PayloadJson.Length == 0)
        {
            return null;
        }

        using var document = JsonDocument.Parse(PayloadJson);
        return CentralJson.Read<T>(document.RootElement);
    }
}

/// <summary>Outcome of a write.</summary>
public enum UpsertStatus
{
    /// <summary>Stored under a new revision.</summary>
    Saved,

    /// <summary>The item already has exactly this content.</summary>
    Unchanged,

    /// <summary>The expected revision is not the current one.</summary>
    Conflict,
}

/// <summary>Result of a write. <see cref="Item"/> is the current item; null only for a conflict on an item that does not exist.</summary>
public sealed record UpsertResult(UpsertStatus Status, LibraryEntry? Item);

/// <summary>What was written.</summary>
public sealed class LibraryChangedEventArgs(Guid id, string kind, long revision, bool deleted) : EventArgs
{
    public Guid Id { get; } = id;
    public string Kind { get; } = kind;
    public long Revision { get; } = revision;
    public bool Deleted { get; } = deleted;
}

/// <summary>
/// The shared library. Every write takes the process-wide write lock and one transaction that also raises the revision counter
/// (design CS5), so the change feed has no gaps.
/// </summary>
public sealed partial class LibraryStore(
    IDbContextFactory<CentralDbContext> contexts, WriteGate gate, BlobStore blobs, AuditLog audit, TimeProvider time, ILogger<LibraryStore> logger)
{
    /// <summary>Raised after every committed write, on the thread of the writer. Unsubscribe when the page goes away.</summary>
    public event EventHandler<LibraryChangedEventArgs>? Changed;

    /// <summary>One item (also a deleted one), or null.</summary>
    public async Task<LibraryEntry?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        LibraryItem? item = await db.Items.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, cancellationToken);
        return item is null ? null : Entry(item);
    }

    /// <summary>The items with these ids (also deleted ones); unknown ids are left out.</summary>
    public async Task<IReadOnlyList<LibraryEntry>> GetManyAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default)
    {
        List<Guid> wanted = [.. ids.Distinct()];
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        List<LibraryItem> items = await db.Items.AsNoTracking().Where(i => wanted.Contains(i.Id)).ToListAsync(cancellationToken);
        return [.. items.Select(Entry)];
    }

    /// <summary>
    /// Items of a kind, ordered by their folded name. <paramref name="search"/> matches name, first line, songbook and number, tags
    /// and the like, ignoring case and diacritics. <paramref name="page"/> starts at 0.
    /// </summary>
    public async Task<PagedList<LibraryEntry>> ListAsync(
        string kind, string? search = null, int page = 0, int pageSize = 50, bool includeDeleted = false, CancellationToken cancellationToken = default)
    {
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        IQueryable<LibraryItem> query = db.Items.AsNoTracking().Where(i => i.Kind == kind);
        if (!includeDeleted)
        {
            query = query.Where(i => !i.Deleted);
        }

        string folded = TextFolding.Fold(search);
        if (folded.Length > 0)
        {
            query = query.Where(i => i.SearchText.Contains(folded));
        }

        int total = await query.CountAsync(cancellationToken);
        List<LibraryItem> items = await query.OrderBy(i => i.SearchText).ThenBy(i => i.Revision)
            .Skip(Math.Max(0, page) * Math.Max(1, pageSize)).Take(Math.Max(1, pageSize))
            .ToListAsync(cancellationToken);
        return new PagedList<LibraryEntry>([.. items.Select(Entry)], total);
    }

    /// <summary>Number of items per kind (not deleted); every known kind has an entry.</summary>
    public async Task<IReadOnlyDictionary<string, int>> CountByKindAsync(CancellationToken cancellationToken = default)
    {
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        var counts = await db.Items.Where(i => !i.Deleted).GroupBy(i => i.Kind).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        return ItemKinds.All.ToDictionary(k => k, k => counts.FirstOrDefault(c => c.Key == k)?.Count ?? 0);
    }

    /// <summary>Payload a page of changes holds at most, unless one item alone is larger.</summary>
    public const long MaxPageBytes = 8 * 1024 * 1024;

    /// <summary>
    /// Items with a revision above <paramref name="since"/>, ascending, at most <paramref name="limit"/> (1 to 500). A null
    /// <paramref name="kinds"/> means all kinds. A page ends early when its payloads reach <see cref="MaxPageBytes"/>.
    /// </summary>
    public async Task<ChangesResponse> GetChangesAsync(long since, int limit, IReadOnlyCollection<string>? kinds = null, CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, SyncProtocol.MaxPageSize);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        string serverId = await StateAsync(db, DatabaseInitializer.ServerIdKey, cancellationToken);
        IQueryable<LibraryItem> query = db.Items.AsNoTracking().Where(i => i.Revision > since);
        if (kinds is not null)
        {
            List<string> wanted = [.. kinds];
            query = query.Where(i => wanted.Contains(i.Kind));
        }

        // One statement with the file of each item, so that a write in between cannot separate an item from its file. Read as a
        // stream, so that what does not fit on the page is never held in memory.
        var rows = query.OrderBy(i => i.Revision).Take(limit + 1)
            .SelectMany(i => db.Blobs.Where(f => f.Hash == i.BlobHash).DefaultIfEmpty(), (item, file) => new { item, file })
            .OrderBy(r => r.item.Revision);
        List<SyncItem> result = [];
        long bytes = 0;
        bool hasMore = false;
        await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            bytes += Encoding.UTF8.GetByteCount(row.item.PayloadJson);
            if (result.Count == limit || (result.Count > 0 && bytes > MaxPageBytes))
            {
                hasMore = true;
                break;
            }

            result.Add(ToSync(Entry(row.item), row.file));
        }

        long next = result.Count > 0 ? result[^1].Revision : since;

        // Read after the items, so that it is never below what this page hands out.
        long latest = await LatestAsync(db, cancellationToken);
        return new ChangesResponse(serverId, result, next, hasMore, latest);
    }

    /// <summary>The form of an item in the sync protocol.</summary>
    public async Task<SyncItem> ToSyncItemAsync(LibraryEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        return (await ToSyncItemsAsync(db, [entry], cancellationToken))[0];
    }

    /// <summary>
    /// Creates or changes an item. <paramref name="payload"/> is the typed record of the kind from <c>Pfc.Central.Contracts</c>.
    /// Without <paramref name="expectedRevision"/> the write always happens; with it, a different current revision gives
    /// <see cref="UpsertStatus.Conflict"/> (0 means "must not exist yet"). Identical content is <see cref="UpsertStatus.Unchanged"/>.
    /// Writing to a deleted item brings it back. Throws <see cref="CentralException"/> for content that is not allowed.
    /// </summary>
    public async Task<UpsertResult> UpsertAsync(
        string kind, Guid? id, object payload, string? blobHash, string actor, long? expectedRevision = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        CanonicalPayload canonical = Payloads.Canonicalize(kind, payload, blobHash);
        Guid itemId = id is { } given && given != Guid.Empty ? given : Guid.NewGuid();
        string? oldBlob;
        LibraryEntry saved;
        using (await gate.EnterAsync(cancellationToken))
        {
            await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
            await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            LibraryItem? item = await db.Items.FirstOrDefaultAsync(i => i.Id == itemId, cancellationToken);
            if (item is not null && item.Kind != kind)
            {
                throw new CentralException(ErrorCodes.BadRequest, "An item with this id is of another kind.");
            }

            if (item is { Deleted: false } && item.ContentHash == canonical.ContentHash)
            {
                return new UpsertResult(UpsertStatus.Unchanged, Entry(item));
            }

            if (expectedRevision is { } expected && expected != (item?.Revision ?? 0))
            {
                return new UpsertResult(UpsertStatus.Conflict, item is null ? null : Entry(item));
            }

            if (canonical.NeedsBlob && (!BlobStore.IsHash(blobHash) || !await db.Blobs.AnyAsync(b => b.Hash == blobHash, cancellationToken)))
            {
                throw new CentralException(ErrorCodes.BlobMissing, "The file of this item has not been uploaded.");
            }

            if (kind == ItemKinds.Bible)
            {
                await RefuseSecondTranslationAsync(db, itemId, (BiblePayload)payload, cancellationToken);
            }

            DateTimeOffset now = time.GetUtcNow();
            bool created = item is null || item.Deleted;
            oldBlob = item?.BlobHash;
            if (item is null)
            {
                item = new LibraryItem { Id = itemId, Kind = kind, CreatedAt = now };
                db.Items.Add(item);
            }

            item.Name = canonical.Name;
            item.SearchText = canonical.SearchText;
            item.PayloadJson = canonical.Json;
            item.ContentHash = canonical.ContentHash;
            item.BlobHash = blobHash;
            item.Deleted = false;
            item.UpdatedAt = now;
            item.UpdatedBy = actor;
            item.Revision = await NextRevisionAsync(db, cancellationToken);
            audit.Append(db, actor, created ? "created" : "updated", kind, item.Name);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            saved = Entry(item);
        }

        await AfterWriteAsync(saved, oldBlob == blobHash ? null : oldBlob);
        return new UpsertResult(UpsertStatus.Saved, saved);
    }

    /// <summary>
    /// Deletes an item, leaving a tombstone. Returns the tombstone (<see cref="UpsertStatus.Saved"/>), <see cref="UpsertStatus.Unchanged"/>
    /// when it was deleted already, or <see cref="UpsertStatus.Conflict"/> when it does not exist or has another revision than expected.
    /// </summary>
    public async Task<UpsertResult> DeleteAsync(Guid id, string actor, long? expectedRevision = null, CancellationToken cancellationToken = default)
    {
        string? oldBlob;
        LibraryEntry deleted;
        using (await gate.EnterAsync(cancellationToken))
        {
            await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
            await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            LibraryItem? item = await db.Items.FirstOrDefaultAsync(i => i.Id == id, cancellationToken);
            if (item is null || (expectedRevision is { } expected && expected != item.Revision))
            {
                return new UpsertResult(UpsertStatus.Conflict, item is null ? null : Entry(item));
            }

            if (item.Deleted)
            {
                return new UpsertResult(UpsertStatus.Unchanged, Entry(item));
            }

            oldBlob = item.BlobHash;
            item.Deleted = true;
            item.PayloadJson = string.Empty;
            item.SearchText = TextFolding.Fold(item.Name);
            item.ContentHash = string.Empty;
            item.BlobHash = null;
            item.UpdatedAt = time.GetUtcNow();
            item.UpdatedBy = actor;
            item.Revision = await NextRevisionAsync(db, cancellationToken);
            audit.Append(db, actor, "deleted", item.Kind, item.Name);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            deleted = Entry(item);
        }

        await AfterWriteAsync(deleted, oldBlob);
        return new UpsertResult(UpsertStatus.Saved, deleted);
    }

    /// <summary>The highest revision handed out.</summary>
    public async Task<long> LatestRevisionAsync(CancellationToken cancellationToken = default)
    {
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        return await LatestAsync(db, cancellationToken);
    }

    /// <summary>The id of this server's database.</summary>
    public async Task<string> ServerIdAsync(CancellationToken cancellationToken = default)
    {
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        return await StateAsync(db, DatabaseInitializer.ServerIdKey, cancellationToken);
    }

    // Services name a Bible by its translation id, so two with the same one cannot be told apart.
    private static async Task RefuseSecondTranslationAsync(CentralDbContext db, Guid itemId, BiblePayload bible, CancellationToken cancellationToken)
    {
        string wanted = bible.TranslationId.Trim();
        List<LibraryItem> others = await db.Items.AsNoTracking()
            .Where(i => i.Kind == ItemKinds.Bible && !i.Deleted && i.Id != itemId).ToListAsync(cancellationToken);
        if (others.Any(o => string.Equals(Entry(o).Payload<BiblePayload>()?.TranslationId.Trim(), wanted, StringComparison.OrdinalIgnoreCase)))
        {
            throw new CentralException(ErrorCodes.InvalidPayload, $"There is already a Bible with the translation id \"{wanted}\".");
        }
    }

    private static async Task<string> StateAsync(CentralDbContext db, string key, CancellationToken cancellationToken) =>
        await db.State.AsNoTracking().Where(s => s.Key == key).Select(s => s.Value).SingleAsync(cancellationToken);

    private static async Task<long> LatestAsync(CentralDbContext db, CancellationToken cancellationToken) =>
        long.Parse(await StateAsync(db, DatabaseInitializer.RevisionKey, cancellationToken), CultureInfo.InvariantCulture);

    private static async Task<long> NextRevisionAsync(CentralDbContext db, CancellationToken cancellationToken)
    {
        ServerState counter = await db.State.SingleAsync(s => s.Key == DatabaseInitializer.RevisionKey, cancellationToken);
        long next = long.Parse(counter.Value, CultureInfo.InvariantCulture) + 1;
        counter.Value = next.ToString(CultureInfo.InvariantCulture);
        return next;
    }

    private static async Task<IReadOnlyList<SyncItem>> ToSyncItemsAsync(CentralDbContext db, IReadOnlyList<LibraryEntry> entries, CancellationToken cancellationToken)
    {
        List<string> hashes = [.. entries.Select(e => e.BlobHash).OfType<string>().Distinct()];
        Dictionary<string, BlobRecord> records = hashes.Count == 0
            ? []
            : await db.Blobs.AsNoTracking().Where(b => hashes.Contains(b.Hash)).ToDictionaryAsync(b => b.Hash, cancellationToken);
        return [.. entries.Select(e => ToSync(e, e.BlobHash is { } h ? records.GetValueOrDefault(h) : null))];
    }

    private static SyncItem ToSync(LibraryEntry entry, BlobRecord? file)
    {
        JsonElement? payload = null;
        if (!entry.Deleted)
        {
            using var document = JsonDocument.Parse(entry.PayloadJson);
            payload = document.RootElement.Clone();
        }

        BlobRef? blob = file is null ? null : new BlobRef(file.Hash, file.Size, file.ContentType);
        return new SyncItem(entry.Id, entry.Kind, entry.Revision, entry.Deleted, entry.Name, entry.UpdatedAt, payload, blob);
    }

    private static LibraryEntry Entry(LibraryItem i) =>
        new(i.Id, i.Kind, i.Name, i.Revision, i.Deleted, i.ContentHash, i.BlobHash, i.CreatedAt, i.UpdatedAt, i.UpdatedBy, i.PayloadJson);

    // The write is committed: neither a failing clean-up nor a failing subscriber may turn it into an error.
    private async Task AfterWriteAsync(LibraryEntry entry, string? unusedBlob)
    {
        if (unusedBlob is not null)
        {
            try
            {
                await blobs.DeleteIfUnreferencedAsync(unusedBlob, CancellationToken.None);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbUpdateException or System.Data.Common.DbException)
            {
                LogCleanupFailed(logger, ex);
            }
        }

        var args = new LibraryChangedEventArgs(entry.Id, entry.Kind, entry.Revision, entry.Deleted);
        foreach (EventHandler<LibraryChangedEventArgs> handler in (Changed?.GetInvocationList() ?? []).Cast<EventHandler<LibraryChangedEventArgs>>())
        {
            try
            {
                handler(this, args);
            }
            catch (Exception ex)
            {
                LogSubscriberFailed(logger, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "An unused file could not be removed; it is removed at a later start.")]
    private static partial void LogCleanupFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "A subscriber of library changes failed.")]
    private static partial void LogSubscriberFailed(ILogger logger, Exception exception);
}
