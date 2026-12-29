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
    private const string CopySuffix = LocalEdits.CopySuffix;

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
                    if (!item.Deleted)
                    {
                        await HoldAsync(item, run.Token).ConfigureAwait(false);
                    }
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

    private Task<bool> HoldAsync(SyncItem item, CancellationToken ct) =>
        _db.Sync.TransactionAsync(s =>
        {
            s.HoldPending(item.Id, JsonSerializer.Serialize(item, CentralJson.Options));
            return true;
        }, ct);

    /// <summary>After this many runs in which the disk or the library failed on one item, the others are no longer held up by it.</summary>
    private const int FailuresBeforeSetAside = 3;

    /// <summary>
    /// Runs the apply of one item. A failure of the disk or the library ends the run, until the item failed so often that it is set
    /// aside: it stays pending, is tried and reported at every run, and the rest goes on.
    /// </summary>
    private async Task GuardAsync(SyncItem item, Run run, Func<Task> apply)
    {
        try
        {
            await apply().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            run.Failed.Add(item.Id);
            int failures = await _db.Sync.TransactionAsync(s => s.RecordFailure(item.Id, JsonSerializer.Serialize(item, CentralJson.Options)), run.Token).ConfigureAwait(false);
            if (failures < FailuresBeforeSetAside)
            {
                throw;
            }

            run.Errors.Add($"{item.Kind} \"{item.Name}\": {ex.Message} (set aside after {failures} attempts; tried again at every sync)");
        }
    }

    /// <summary>
    /// Applies one new or changed song, theme, Bible or media item. A failure that concerns only this item leaves it pending for a
    /// later run; a failure of the connection ends the run.
    /// </summary>
    private Task ApplyItemAsync(ICentralApi api, SyncItem item, Run run, bool forceConflict = false) =>
        GuardAsync(item, run, () => ApplyOneAsync(api, item, run, forceConflict));

    private async Task ApplyOneAsync(ICentralApi api, SyncItem item, Run run, bool forceConflict)
    {
        try
        {
            if (item.Kind is ItemKinds.Bible or ItemKinds.Media && item.Blob is { } file && (file.Size < 0 || file.Size > run.MaxBlobBytes))
            {
                throw new CentralApiException(ErrorCodes.TooLarge, "The file is larger than the server allows.");
            }

            switch (item.Kind)
            {
                case ItemKinds.Song when LocalContent.ReadSong(item) is { } song:
                    run.Add(await CommitAsync(item, s => ApplySong(s, item, song, forceConflict, run), run).ConfigureAwait(false));
                    break;
                case ItemKinds.Theme when LocalContent.ReadTheme(item) is { } theme:
                    run.Add(await CommitAsync(item, s => ApplyTheme(s, item, theme, forceConflict, run), run).ConfigureAwait(false));
                    break;
                case ItemKinds.Bible when LocalContent.ReadBible(item) is { } bible && CentralClient.IsHash(item.Blob?.Hash):
                    await ApplyBibleAsync(api, item, bible, run).ConfigureAwait(false);
                    break;
                case ItemKinds.Media when LocalContent.ReadMedia(item) is { } media && CentralClient.IsHash(item.Blob?.Hash):
                    await ApplyMediaAsync(api, item, media, run).ConfigureAwait(false);
                    break;
                default:
                    run.Skip(item.Kind, item.Name, "The server's data for this item cannot be read.");
                    await HoldAsync(item, run.Token).ConfigureAwait(false);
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

    private static Outcome ApplySong(SyncSession s, SyncItem item, SongPayload payload, bool forceConflict, Run run)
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

            if (link is null && TakeUnlinkedSong(s, run, hash) is { } same)
            {
                s.UpsertLink(Link(same, hash)); // the same song is here already
                return new Outcome(ItemKinds.Song);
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

        if (!forceConflict && (hash == link!.ContentHash || hash == link.SentHash))
        {
            s.UpsertLink(Link(existing.Id, hash)); // only changed here (or our own change coming back): keep it, a push sends it
            return new Outcome(ItemKinds.Song);
        }

        LocalCopy? copy = null;
        if (forceConflict || local != link!.ContentHash)
        {
            string title = existing.Title + CopySuffix;
            long copyId = s.SaveSong(existing with { Id = 0, SourceKey = null, Title = title });
            s.SetLocalOnly(ItemKinds.Song, LocalContent.Id(copyId), LocalContent.SongHash(s.GetSong(copyId)!));
            copy = new LocalCopy(existing.Title, title);
        }

        s.SaveSong(incoming);
        s.UpsertLink(Link(existing.Id, hash));
        return new Outcome(ItemKinds.Song, Change.Updated) { Copy = copy };
    }

    private Outcome ApplyTheme(SyncSession s, SyncItem item, ThemePayload payload, bool forceConflict, Run run)
    {
        SyncLink? link = s.GetLinkByCentralId(item.Id);
        Theme? existing = link is null ? null : s.GetTheme(LocalContent.Id(link.LocalKey));
        Guid? mediaId = payload.BackgroundMediaId;
        string? path = mediaId is { } m ? MediaPath(s, m) : null;
        string? reference = mediaId is null ? null : (path is null ? LocalContent.PendingPrefix : string.Empty) + mediaId.Value.ToString("D");
        Theme incoming = WithLocalPictures(s, payload.Theme, existing) with { Id = existing?.Id ?? 0, BackgroundImagePath = path };
        string hash = CentralJson.ContentHash(ItemKinds.Theme, ThemePayload.From(payload.Theme, mediaId));

        SyncLink Link(long id, string? blob) => new(ItemKinds.Theme, LocalContent.Id(id), item.Id, item.Revision, hash, blob);

        if (existing is null)
        {
            if (link is not null && link.Revision == item.Revision && !forceConflict)
            {
                return new Outcome(ItemKinds.Theme);
            }

            if (link is null && TakeUnlinkedTheme(s, run, ThemeMatchKey(s, payload.Theme, mediaId)) is { } same)
            {
                // The same theme is here already; it now shows the downloaded pictures.
                bool pictures = path is not null || ThemeLayout.AllBlocks(payload.Theme).Any(b => b.MediaId is not null);
                if (pictures)
                {
                    s.SaveTheme(WithLocalPictures(s, incoming, s.GetTheme(same)) with { Id = same });
                }

                s.UpsertLink(Link(same, reference));
                return new Outcome(ItemKinds.Theme, pictures ? Change.Updated : Change.None);
            }

            s.UpsertLink(Link(s.SaveTheme(incoming), reference));
            return new Outcome(ItemKinds.Theme, Change.Added);
        }

        if (!forceConflict && link!.Revision > 0 && link.Revision == item.Revision && !WasStoredWithoutBlocks(payload, hash, link))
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

        if (!forceConflict && (hash == link!.ContentHash || hash == link.SentHash))
        {
            s.UpsertLink(Link(existing.Id, link.BlobHash));
            return new Outcome(ItemKinds.Theme);
        }

        LocalCopy? copy = null;
        if (forceConflict || local != link!.ContentHash)
        {
            string name = existing.Name + CopySuffix;
            long copyId = s.SaveTheme(existing with { Id = 0, Name = name });
            s.SetLocalOnly(ItemKinds.Theme, LocalContent.Id(copyId), LocalContent.ThemeHash(s, _media, s.GetTheme(copyId)!, null));
            copy = new LocalCopy(existing.Name, name);
        }

        s.SaveTheme(incoming);
        s.UpsertLink(Link(existing.Id, reference));
        return new Outcome(ItemKinds.Theme, Change.Updated) { Copy = copy };
    }

    /// <summary>
    /// A version of the application from before the blocks read this revision and left out what it did not know. The new version reads
    /// everything again, and takes the whole theme then.
    /// </summary>
    private static bool WasStoredWithoutBlocks(ThemePayload payload, string hash, SyncLink link)
    {
        if (link.ContentHash == hash)
        {
            return false;
        }

        Theme known = payload.Theme with { Kind = ThemeKind.General, Blocks = null, TitleBlocks = null, HideVerseNumbers = false, RunOnVerses = false };
        // The first version with blocks did not know the central pictures in them.
        Theme withoutMedia = ThemeLayout.MapBlocks(payload.Theme, b => b with { MediaId = null });
        return link.ContentHash == CentralJson.ContentHash(ItemKinds.Theme, ThemePayload.From(known, payload.BackgroundMediaId))
            || link.ContentHash == CentralJson.ContentHash(ItemKinds.Theme, ThemePayload.From(withoutMedia, payload.BackgroundMediaId));
    }

    /// <summary>
    /// The files of the pictures in the blocks: the downloaded one of central media, else the file that was chosen on this computer for
    /// the same block. A picture that is still to be downloaded gets its file at the end of the run (<see cref="ShowPicturesAsync"/>).
    /// </summary>
    private Theme WithLocalPictures(SyncSession s, Theme theme, Theme? local)
    {
        var paths = new Dictionary<(string, Guid?), string>();
        foreach (ThemeBlock block in local is null ? [] : ThemeLayout.AllBlocks(local))
        {
            if (block.ImagePath is { } path)
            {
                paths.TryAdd((block.Id, block.MediaId), path);
            }
        }

        return ThemeLayout.MapPictures(theme, b => b.Content != ThemeBlockContent.Picture ? null
            : (b.MediaId is { } media ? MediaPath(s, media) : null) ?? paths.GetValueOrDefault((b.Id, b.MediaId)));
    }

    // ------------------------------------------------------------------ matching identical items

    /// <summary>A local song without a link that has this content; each is given out once.</summary>
    private static long? TakeUnlinkedSong(SyncSession s, Run run, string hash)
    {
        if (run.UnlinkedSongs is null)
        {
            var linked = s.ListLinks(ItemKinds.Song).Select(l => l.LocalKey).ToHashSet(StringComparer.Ordinal);
            run.UnlinkedSongs = ByContent(s.ListSongs().Where(x => !linked.Contains(LocalContent.Id(x.Id))).Select(x => (LocalContent.SongHash(x), x.Id)));
        }

        return Take(run.UnlinkedSongs, hash, id => s.GetSong(id) is not null && s.GetLink(ItemKinds.Song, LocalContent.Id(id)) is null);
    }

    private static long? TakeUnlinkedTheme(SyncSession s, Run run, string key)
    {
        if (run.UnlinkedThemes is null)
        {
            var linked = s.ListLinks(ItemKinds.Theme).Select(l => l.LocalKey).ToHashSet(StringComparer.Ordinal);
            run.UnlinkedThemes = ByContent(s.ListThemes().Where(x => !linked.Contains(LocalContent.Id(x.Id))).SelectMany(x => ThemeMatchKeys(x).Select(key => (key, x.Id))));
        }

        return Take(run.UnlinkedThemes, key, id => s.GetTheme(id) is not null && s.GetLink(ItemKinds.Theme, LocalContent.Id(id)) is null);
    }

    private static Dictionary<string, Queue<long>> ByContent(IEnumerable<(string Key, long Id)> items) =>
        items.GroupBy(i => i.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => new Queue<long>(g.Select(i => i.Id)), StringComparer.Ordinal);

    private static long? Take(Dictionary<string, Queue<long>> index, string key, Func<long, bool> stillFree)
    {
        while (index.TryGetValue(key, out Queue<long>? ids) && ids.TryDequeue(out long id))
        {
            if (stillFree(id))
            {
                return id;
            }
        }

        return null;
    }

    /// <summary>
    /// A theme's content with its pictures compared by the bytes of the files, not by where they are. A server theme that says nothing about
    /// the pictures in its blocks (an older version sent it) is also the same as one that has them.
    /// </summary>
    private static IEnumerable<string> ThemeMatchKeys(Theme theme)
    {
        string background = PictureOf(theme.BackgroundImagePath);
        string plain = ThemeMatchKey(theme, background, _ => string.Empty);
        string whole = ThemeMatchKey(theme, background, b => PictureOf(b.ImagePath));
        return plain == whole ? [whole] : [whole, plain];

        static string PictureOf(string? path) => path is null ? string.Empty : File.Exists(path) ? FileHash(path) : "missing:" + path;
    }

    private static string ThemeMatchKey(SyncSession s, Theme theme, Guid? mediaId)
    {
        string PictureOf(Guid? media) => media is { } id ? s.GetLinkByCentralId(id)?.BlobHash ?? "pending:" + id.ToString("D") : string.Empty;
        return ThemeMatchKey(theme, PictureOf(mediaId), b => PictureOf(b.MediaId));
    }

    private static string ThemeMatchKey(Theme theme, string background, Func<ThemeBlock, string> picture) =>
        CentralJson.ContentHash(ItemKinds.Theme, ThemePayload.From(ThemeLayout.MapBlocks(theme, b => b with { MediaId = null }), null))
        + "|" + background + string.Concat(ThemeLayout.AllBlocks(theme).Where(b => b.Content == ThemeBlockContent.Picture).Select(b => "|" + picture(b)));

    private static string FileHash(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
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
        bool replacesLocal = installed && link is null && await _db.Sync.GetAsync(ItemKinds.Bible, id, run.Token).ConfigureAwait(false) is null;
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
            var issues = new List<SyncIssue>();
            if (old is not null && old.LocalKey != id)
            {
                if (UsedBy(s, old.LocalKey) is { } service)
                {
                    issues.Add(new SyncIssue(ItemKinds.Bible, old.LocalKey, $"Kept the old translation id \"{old.LocalKey}\" because it is used in service \"{service.Name}\"."));
                }
                else
                {
                    s.DeleteBible(old.LocalKey);
                }
            }

            if (replacesLocal)
            {
                issues.Add(new SyncIssue(ItemKinds.Bible, id, $"replaced the local translation {id} by the central one"));
            }

            s.UpsertLink(new SyncLink(ItemKinds.Bible, id, item.Id, item.Revision, hash, blob.Hash));
            return new Outcome(ItemKinds.Bible, replacesLocal ? Change.Updated : old is null ? Change.Added : unchanged ? Change.None : Change.Updated) { Issues = issues };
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
            if (MediaFolder.SamePath(oldPath, relative))
            {
                key = old!.LocalKey;
            }
            else if (s.GetLink(ItemKinds.Media, key) is not null)
            {
                key = relative + "|" + item.Id.ToString("N");
            }

            s.UpsertLink(new SyncLink(ItemKinds.Media, key, item.Id, item.Revision, hash, blob.Hash));
            var services = new List<long>();
            if (oldPath is not null && !MediaFolder.SamePath(oldPath, relative))
            {
                // A file that other media items use too: only what showed THIS item moves to the new file.
                Repoint(s, _media.Absolute(oldPath), path, IsUsedByOtherMedia(s, oldPath) ? item.Id : null, services);
                AddObsolete(s, oldPath);
            }

            Change change = old is null ? Change.Added : old.ContentHash != hash || downloaded ? Change.Updated : Change.None;
            return new Outcome(ItemKinds.Media, change) { ServiceIds = services };
        }, run).ConfigureAwait(false);
        run.Add(outcome);
    }

    private static bool IsUsedByOtherMedia(SyncSession s, string relative) =>
        s.ListLinks(ItemKinds.Media).Any(l => MediaFolder.SamePath(MediaFolder.PathOfKey(l.LocalKey), relative));

    /// <summary>
    /// The file of a media item was replaced: themes and services that showed the old file show the new one. When
    /// <paramref name="only"/> is given, only those that are known to show that media item move. None of this is a local change.
    /// </summary>
    private void Repoint(SyncSession s, string oldPath, string newPath, Guid? only, List<long> changedServices)
    {
        foreach (Theme theme in s.ListThemes().Where(t => MediaFolder.SamePath(t.BackgroundImagePath, oldPath)))
        {
            if (only is null || LocalContent.ReferenceId(s.GetLink(ItemKinds.Theme, LocalContent.Id(theme.Id))?.BlobHash) == only)
            {
                s.SaveTheme(theme with { BackgroundImagePath = newPath });
            }
        }

        foreach (Service service in s.ListServices())
        {
            SyncLink? link = s.GetLink(ItemKinds.Service, LocalContent.Id(service.Id));
            Dictionary<string, Guid> shown = MediaOfEntries(link);
            bool Moves(ServiceItem i) => i is ImageItem image && MediaFolder.SamePath(image.Path, oldPath)
                && (only is null || (shown.TryGetValue(i.Id, out Guid media) && media == only));
            if (!service.Items.Any(Moves))
            {
                continue;
            }

            Service next = service with { Items = service.Items.Select(i => Moves(i) ? (ImageItem)i with { Path = newPath } : i).ToList() };
            SaveRewritten(s, service, next, link);
            changedServices.Add(service.Id);
        }
    }

    /// <summary>Stores a service whose file paths moved; one that was unchanged stays unchanged.</summary>
    private static void SaveRewritten(SyncSession s, Service before, Service after, SyncLink? link)
    {
        bool unchanged = link is not null && link.ContentHash == LocalContent.ServiceHash(before);
        s.SaveService(after);
        if (unchanged)
        {
            s.UpsertLink(link! with { ContentHash = LocalContent.ServiceHash(s.GetService(after.Id)!) });
        }
    }
}
