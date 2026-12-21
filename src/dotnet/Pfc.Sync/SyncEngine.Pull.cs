// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using System.Xml;
using Pfc.Central.Contracts;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Sync;

/// <summary>
/// Pull: songs, themes, Bibles and media are applied page by page. Services and deletions wait until everything has arrived
/// (they depend on other items); they are stored as pending rows, so that an interrupted run finishes them later.
/// </summary>
public sealed partial class SyncEngine
{
    private const string CopySuffix = " (local copy)";

    private async Task PullAsync(ICentralApi api, Run run)
    {
        int done = 0;
        while (true)
        {
            ChangesResponse page = await api.GetChangesAsync(run.Cursor, SyncProtocol.DefaultPageSize, run.Token).ConfigureAwait(false);
            foreach (SyncItem item in page.Items.OrderBy(i => Order(i.Kind)))
            {
                run.Token.ThrowIfCancellationRequested();
                if (!ItemKinds.IsKnown(item.Kind))
                {
                    run.Skip(item.Kind, item.Name, "This version of the application does not know this kind of item.");
                }
                else if (item.Deleted || item.Kind == ItemKinds.Service)
                {
                    await DeferAsync(item, run.Token).ConfigureAwait(false);
                }
                else
                {
                    await ApplyItemAsync(api, item, run).ConfigureAwait(false);
                }

                run.Report("pull", ++done);
            }

            if (page.HasMore && page.NextCursor <= run.Cursor)
            {
                throw new CentralApiException("http_error", "The server's change list does not advance.");
            }

            long next = Math.Max(run.Cursor, page.NextCursor);
            await _db.Settings.SetAsync(SyncSettingKeys.Cursor, next.ToString(System.Globalization.CultureInfo.InvariantCulture), run.Token).ConfigureAwait(false);
            run.Cursor = next;
            if (!page.HasMore)
            {
                return;
            }
        }
    }

    private static int Order(string kind)
    {
        for (int i = 0; i < ItemKinds.All.Count; i++)
        {
            if (ItemKinds.All[i] == kind)
            {
                return i;
            }
        }

        return ItemKinds.All.Count;
    }

    private Task<bool> DeferAsync(SyncItem item, CancellationToken ct) =>
        _db.Sync.TransactionAsync(s =>
        {
            s.PutPending(item.Id, JsonSerializer.Serialize(item, CentralJson.Options));
            return true;
        }, ct);

    /// <summary>
    /// Applies one new or changed song, theme, Bible or media item. A failure that concerns only this item leaves it pending for a
    /// later run; a failure of the connection or the disk ends the run.
    /// </summary>
    private async Task ApplyItemAsync(ICentralApi api, SyncItem item, Run run, bool forceConflict = false)
    {
        try
        {
            switch (item.Kind)
            {
                case ItemKinds.Song when LocalContent.ReadSong(item) is { } song:
                    run.Add(await CommitAsync(item, s => ApplySong(s, item, song, forceConflict), run).ConfigureAwait(false));
                    break;
                case ItemKinds.Theme when LocalContent.ReadTheme(item) is { } theme:
                    run.Add(await CommitAsync(item, s => ApplyTheme(s, item, theme, forceConflict), run).ConfigureAwait(false));
                    break;
                case ItemKinds.Bible when LocalContent.ReadBible(item) is { } bible && CentralClient.IsHash(item.Blob?.Hash):
                    await ApplyBibleAsync(api, item, bible, run).ConfigureAwait(false);
                    break;
                case ItemKinds.Media when LocalContent.ReadMedia(item) is { } media && CentralClient.IsHash(item.Blob?.Hash):
                    await ApplyMediaAsync(api, item, media, run).ConfigureAwait(false);
                    break;
                default:
                    run.Skip(item.Kind, item.Name, "The server's data for this item cannot be read.");
                    await _db.Sync.TransactionAsync(s => { s.DeletePending(item.Id); return true; }, run.Token).ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception ex) when (ex is CentralApiException { ConcernsOneItem: true } or StorageException or XmlException or InvalidDataException)
        {
            run.Failed.Add(item.Id);
            run.Errors.Add($"{item.Kind} \"{item.Name}\": {ex.Message}");
            await DeferAsync(item, run.Token).ConfigureAwait(false);
        }
    }

    /// <summary>One transaction for an item and its link; the pending row goes with it.</summary>
    private Task<Outcome> CommitAsync(SyncItem item, Func<SyncSession, Outcome> apply, Run run) =>
        _db.Sync.TransactionAsync(s =>
        {
            SyncLink? link = s.GetLinkByCentralId(item.Id);
            if (link is not null && link.Kind != item.Kind)
            {
                s.DeletePending(item.Id);
                return new Outcome(item.Kind) { Issues = [new SyncIssue(item.Kind, item.Name, "The id belongs to an item of another kind.")] };
            }

            Outcome outcome = apply(s);
            s.DeletePending(item.Id);
            return outcome;
        }, run.Token);

    // ------------------------------------------------------------------ songs and themes

    private static Outcome ApplySong(SyncSession s, SyncItem item, SongPayload payload, bool forceConflict)
    {
        SyncLink? link = s.GetLinkByCentralId(item.Id);
        Song? existing = link is null ? null : s.GetSong(LocalContent.Id(link.LocalKey));
        Song incoming = payload.ToSong(existing);
        string hash = LocalContent.SongHash(incoming);

        SyncLink Link(long id, string contentHash) => new(ItemKinds.Song, LocalContent.Id(id), item.Id, item.Revision, contentHash);

        if (existing is null)
        {
            if (link is not null && link.Revision == item.Revision && !forceConflict)
            {
                return new Outcome(ItemKinds.Song); // deleted here, unchanged there
            }

            s.UpsertLink(Link(s.SaveSong(incoming), hash));
            return new Outcome(ItemKinds.Song, Change.Added);
        }

        if (!forceConflict && link!.Revision > 0 && link.Revision == item.Revision)
        {
            return new Outcome(ItemKinds.Song);
        }

        string local = LocalContent.SongHash(existing);
        if (local == hash)
        {
            s.UpsertLink(Link(existing.Id, hash));
            return new Outcome(ItemKinds.Song);
        }

        if (!forceConflict && hash == link!.ContentHash)
        {
            s.UpsertLink(Link(existing.Id, hash)); // only changed here: keep it, a push sends it
            return new Outcome(ItemKinds.Song);
        }

        LocalCopy? copy = null;
        if (forceConflict || local != link!.ContentHash)
        {
            string title = existing.Title + CopySuffix;
            long copyId = s.SaveSong(existing with { Id = 0, SourceKey = null, Title = title });
            copy = new LocalCopy(LocalContent.Id(copyId), existing.Title, title);
        }

        s.SaveSong(incoming);
        s.UpsertLink(Link(existing.Id, hash));
        return new Outcome(ItemKinds.Song, Change.Updated) { Copy = copy };
    }

    private Outcome ApplyTheme(SyncSession s, SyncItem item, ThemePayload payload, bool forceConflict)
    {
        SyncLink? link = s.GetLinkByCentralId(item.Id);
        Theme? existing = link is null ? null : s.GetTheme(LocalContent.Id(link.LocalKey));
        Guid? mediaId = payload.BackgroundMediaId;
        string? path = mediaId is { } m ? MediaPath(s, m) : null;
        string? reference = mediaId is null ? null : (path is null ? LocalContent.PendingPrefix : string.Empty) + mediaId.Value.ToString("D");
        Theme incoming = payload.Theme with { Id = existing?.Id ?? 0, BackgroundImagePath = path };
        string hash = CentralJson.ContentHash(ItemKinds.Theme, ThemePayload.From(payload.Theme, mediaId));

        SyncLink Link(long id, string? blob) => new(ItemKinds.Theme, LocalContent.Id(id), item.Id, item.Revision, hash, blob);

        if (existing is null)
        {
            if (link is not null && link.Revision == item.Revision && !forceConflict)
            {
                return new Outcome(ItemKinds.Theme);
            }

            s.UpsertLink(Link(s.SaveTheme(incoming), reference));
            return new Outcome(ItemKinds.Theme, Change.Added);
        }

        if (!forceConflict && link!.Revision > 0 && link.Revision == item.Revision)
        {
            return new Outcome(ItemKinds.Theme);
        }

        string local = LocalContent.ThemeHash(s, _media, existing, link);
        if (local == hash)
        {
            bool fill = existing.BackgroundImagePath is null && path is not null;
            if (fill)
            {
                s.SaveTheme(incoming);
            }

            s.UpsertLink(Link(existing.Id, reference));
            return new Outcome(ItemKinds.Theme, fill ? Change.Updated : Change.None);
        }

        if (!forceConflict && hash == link!.ContentHash)
        {
            s.UpsertLink(Link(existing.Id, link.BlobHash));
            return new Outcome(ItemKinds.Theme);
        }

        LocalCopy? copy = null;
        if (forceConflict || local != link!.ContentHash)
        {
            string name = existing.Name + CopySuffix;
            long copyId = s.SaveTheme(existing with { Id = 0, Name = name });
            copy = new LocalCopy(LocalContent.Id(copyId), existing.Name, name);
        }

        s.SaveTheme(incoming);
        s.UpsertLink(Link(existing.Id, reference));
        return new Outcome(ItemKinds.Theme, Change.Updated) { Copy = copy };
    }

    /// <summary>The downloaded file of a central media item, or null.</summary>
    private string? MediaPath(SyncSession s, Guid mediaId)
    {
        if (s.GetLinkByCentralId(mediaId) is not { Kind: ItemKinds.Media } link)
        {
            return null;
        }

        string path = _media.Absolute(MediaFolder.PathOfKey(link.LocalKey));
        return File.Exists(path) ? path : null;
    }

    // ------------------------------------------------------------------ Bibles and media

    private async Task ApplyBibleAsync(ICentralApi api, SyncItem item, BiblePayload payload, Run run)
    {
        string id = payload.TranslationId.Trim();
        BlobRef blob = item.Blob!;
        string hash = CentralJson.ContentHash(ItemKinds.Bible, payload, blob.Hash);
        SyncLink? link = await _db.Sync.GetByCentralIdAsync(item.Id, run.Token).ConfigureAwait(false);
        bool installed = await _db.Bibles.GetAsync(id, run.Token).ConfigureAwait(false) is not null;
        bool unchanged = link is { Kind: ItemKinds.Bible } && link.LocalKey == id && link.BlobHash == blob.Hash && link.ContentHash == hash && installed;
        if (!unchanged)
        {
            Directory.CreateDirectory(_media.Root);
            string temp = Path.Combine(_media.Root, "bible-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await api.DownloadBlobAsync(blob, temp, run.Token).ConfigureAwait(false);
                await using var xml = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                await _db.Bibles.ImportZefaniaAsync(xml, id, payload.Name, payload.Language, payload.LicenceNote, run.Token).ConfigureAwait(false);
            }
            finally
            {
                File.Delete(temp);
            }
        }

        run.Add(await CommitAsync(item, s =>
        {
            SyncLink? old = s.GetLinkByCentralId(item.Id);
            if (old is not null && old.LocalKey != id)
            {
                s.DeleteBible(old.LocalKey);
            }

            s.UpsertLink(new SyncLink(ItemKinds.Bible, id, item.Id, item.Revision, hash, blob.Hash));
            return new Outcome(ItemKinds.Bible, old is null ? Change.Added : unchanged ? Change.None : Change.Updated);
        }, run).ConfigureAwait(false));
    }

    private async Task ApplyMediaAsync(ICentralApi api, SyncItem item, MediaPayload payload, Run run)
    {
        BlobRef blob = item.Blob!;
        string relative = MediaFolder.Relative(blob.Hash, payload.FileName);
        string path = _media.Absolute(relative);
        var file = new FileInfo(path);
        bool downloaded = !file.Exists || file.Length != blob.Size;
        if (downloaded)
        {
            await api.DownloadBlobAsync(blob, path, run.Token).ConfigureAwait(false);
        }

        string hash = CentralJson.ContentHash(ItemKinds.Media, payload, blob.Hash);
        Outcome outcome = await CommitAsync(item, s =>
        {
            SyncLink? old = s.GetLinkByCentralId(item.Id);
            string? oldPath = old is null ? null : MediaFolder.PathOfKey(old.LocalKey);
            string key = relative;
            if (oldPath == relative)
            {
                key = old!.LocalKey;
            }
            else if (s.GetLink(ItemKinds.Media, key) is not null)
            {
                key = relative + "|" + item.Id.ToString("N");
            }

            s.UpsertLink(new SyncLink(ItemKinds.Media, key, item.Id, item.Revision, hash, blob.Hash));
            if (oldPath is not null && oldPath != relative && !IsUsedByOtherMedia(s, oldPath))
            {
                Repoint(s, _media.Absolute(oldPath), path);
            }

            Change change = old is null ? Change.Added : old.ContentHash != hash || downloaded ? Change.Updated : Change.None;
            return new Outcome(ItemKinds.Media, change) { ObsoleteFile = oldPath != relative ? oldPath : null };
        }, run).ConfigureAwait(false);
        run.Add(outcome);
        await DeleteIfUnusedAsync(outcome.ObsoleteFile, run.Token).ConfigureAwait(false);
    }

    private static bool IsUsedByOtherMedia(SyncSession s, string relative) =>
        s.ListLinks(ItemKinds.Media).Any(l => MediaFolder.PathOfKey(l.LocalKey) == relative);

    /// <summary>The file of a media item was replaced: themes and services that showed the old file show the new one.</summary>
    private static void Repoint(SyncSession s, string oldPath, string newPath)
    {
        foreach (Theme theme in s.ListThemes().Where(t => t.BackgroundImagePath == oldPath))
        {
            s.SaveTheme(theme with { BackgroundImagePath = newPath });
        }

        foreach (Service service in s.ListServices().Where(x => x.Items.OfType<ImageItem>().Any(i => i.Path == oldPath)))
        {
            SyncLink? link = s.GetLink(ItemKinds.Service, LocalContent.Id(service.Id));
            bool unchanged = link is not null && link.ContentHash == LocalContent.ServiceHash(service);
            Service next = service with { Items = service.Items.Select(i => i is ImageItem img && img.Path == oldPath ? img with { Path = newPath } : i).ToList() };
            s.SaveService(next);
            if (unchanged)
            {
                s.UpsertLink(link! with { ContentHash = LocalContent.ServiceHash(next) });
            }
        }
    }

    private async Task DeleteIfUnusedAsync(string? relative, CancellationToken ct)
    {
        if (relative is null)
        {
            return;
        }

        string path = _media.Absolute(relative);
        bool used = await _db.Sync.TransactionAsync(s => IsUsedByOtherMedia(s, relative)
            || s.ListThemes().Any(t => t.BackgroundImagePath == path)
            || s.ListServices().Any(x => x.Items.OfType<ImageItem>().Any(i => i.Path == path)), ct).ConfigureAwait(false);
        if (!used)
        {
            File.Delete(path);
        }
    }
}
