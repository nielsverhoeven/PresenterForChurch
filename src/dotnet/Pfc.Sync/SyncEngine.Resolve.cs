// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using Pfc.Central.Contracts;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Sync;

/// <summary>After the pull: retries, backgrounds that arrived later, services, then deletions.</summary>
public sealed partial class SyncEngine
{
    private static readonly string[] DeletionOrder = [ItemKinds.Service, ItemKinds.Song, ItemKinds.Theme, ItemKinds.Media, ItemKinds.Bible];

    private async Task ResolveAsync(ICentralApi api, Run run)
    {
        IReadOnlyList<string> rows = await _db.Sync.TransactionAsync(s => s.ListPending(), run.Token).ConfigureAwait(false);
        var pending = rows.Select(r => JsonSerializer.Deserialize<SyncItem>(r, CentralJson.Options)!).ToList();
        int done = 0;

        foreach (SyncItem item in pending.Where(p => !p.Deleted && p.Kind != ItemKinds.Service && !run.Failed.Contains(p.Id)).OrderBy(p => Order(p.Kind)))
        {
            await ApplyItemAsync(api, item, run).ConfigureAwait(false);
            run.Report("resolve", ++done);
        }

        List<SyncItem> services = pending.Where(p => !p.Deleted && p.Kind == ItemKinds.Service && !run.Failed.Contains(p.Id)).ToList();
        await FetchMissingReferencesAsync(api, services, run).ConfigureAwait(false);
        run.Count(ItemKinds.Theme, updated: await ShowPicturesAsync(run.Token).ConfigureAwait(false));

        foreach (SyncItem item in services)
        {
            await GuardAsync(item, run, async () => run.Add(await _db.Sync.TransactionAsync(s => ApplyService(s, item), run.Token).ConfigureAwait(false)))
                .ConfigureAwait(false);
            run.Report("resolve", ++done);
        }

        foreach (SyncItem item in pending.Where(p => p.Deleted && !run.Failed.Contains(p.Id)).OrderBy(p => Array.IndexOf(DeletionOrder, p.Kind)).ThenBy(p => p.Revision))
        {
            await GuardAsync(item, run, async () => run.Add(await _db.Sync.TransactionAsync(s =>
            {
                Outcome o = ApplyDeletion(s, item);
                s.DeletePending(item.Id);
                return o;
            }, run.Token).ConfigureAwait(false))).ConfigureAwait(false);
            run.Report("resolve", ++done);
        }
    }

    /// <summary>
    /// A service can point to something the change list will not bring again (deleted on this computer, say): such items are read
    /// once more from the start of the list. What stays unresolved keeps the service pending and is reported.
    /// </summary>
    private async Task FetchMissingReferencesAsync(ICentralApi api, IReadOnlyList<SyncItem> services, Run run)
    {
        Dictionary<Guid, string> missing = await _db.Sync.TransactionAsync(s =>
        {
            var found = new Dictionary<Guid, string>();
            foreach (SyncItem item in services)
            {
                SyncLink? link = s.GetLinkByCentralId(item.Id);
                if (LocalContent.ReadService(item) is not { Status: ServiceStatus.Ready } payload || (link is not null && link.Kind != ItemKinds.Service))
                {
                    continue;
                }

                Service? existing = link is null ? null : s.GetService(LocalContent.Id(link.LocalKey));
                if (link is null || link.Revision != item.Revision || (existing is not null && LocalContent.ServiceHash(existing) == link.ContentHash))
                {
                    BuildService(s, payload, 0, [], found);
                }
            }

            return found;
        }, run.Token).ConfigureAwait(false);

        await FetchAsync(api, run, missing).ConfigureAwait(false);
    }

    /// <summary>Reads the change list from the start, only for the given kinds, and applies only the wanted items.</summary>
    private async Task FetchAsync(ICentralApi api, Run run, Dictionary<Guid, string> wanted)
    {
        if (wanted.Count == 0)
        {
            return;
        }

        string[] kinds = wanted.Values.Distinct().ToArray();
        long since = 0;
        while (wanted.Count > 0)
        {
            ChangesResponse page = await api.GetChangesAsync(since, SyncProtocol.DefaultPageSize, kinds, run.Token).ConfigureAwait(false);
            foreach (SyncItem item in page.Items.OrderBy(i => Order(i.Kind)))
            {
                run.Token.ThrowIfCancellationRequested();
                if (!wanted.Remove(item.Id) || item.Deleted || run.Failed.Contains(item.Id))
                {
                    continue;
                }

                await _db.Sync.TransactionAsync(s => ForgetLinkWithoutItem(s, item.Id), run.Token).ConfigureAwait(false);
                await ApplyItemAsync(api, item, run).ConfigureAwait(false);
            }

            if (!page.HasMore || page.NextCursor <= since)
            {
                return;
            }

            since = page.NextCursor;
        }
    }

    /// <summary>A link to a song or theme that is gone would keep it from being added again.</summary>
    private static bool ForgetLinkWithoutItem(SyncSession s, Guid centralId) =>
        s.GetLinkByCentralId(centralId) is { } link
        && ((link.Kind == ItemKinds.Song && s.GetSong(LocalContent.Id(link.LocalKey)) is null)
            || (link.Kind == ItemKinds.Theme && s.GetTheme(LocalContent.Id(link.LocalKey)) is null))
        && s.DeleteLink(link.Kind, link.LocalKey);

    /// <summary>
    /// Themes whose background arrived after the theme itself, and the files of the central pictures in blocks: those that arrived
    /// later, were replaced on the server or are in a library folder that was moved.
    /// </summary>
    private Task<int> ShowPicturesAsync(CancellationToken ct) =>
        _db.Sync.TransactionAsync(s =>
        {
            int count = 0;
            foreach (SyncLink link in s.ListLinks(ItemKinds.Theme).Where(l => l.BlobHash?.StartsWith(LocalContent.PendingPrefix, StringComparison.Ordinal) == true))
            {
                if (LocalContent.ReferenceId(link.BlobHash) is { } media
                    && s.GetTheme(LocalContent.Id(link.LocalKey)) is { BackgroundImagePath: null } theme
                    && MediaPath(s, media) is { } path)
                {
                    s.SaveTheme(theme with { BackgroundImagePath = path });
                    s.UpsertLink(link with { BlobHash = media.ToString("D") });
                    count++;
                }
            }

            foreach (Theme theme in s.ListThemes())
            {
                Theme shown = ThemeLayout.MapBlocks(theme, b =>
                    b is { Content: ThemeBlockContent.Picture, MediaId: { } media } && MediaPath(s, media) is { } path && !MediaFolder.SamePath(path, b.ImagePath)
                        ? b with { ImagePath = path } : b);
                if (!ReferenceEquals(shown, theme))
                {
                    s.SaveTheme(shown);
                    count++;
                }
            }

            return count;
        }, ct);

    // ------------------------------------------------------------------ services

    private Outcome ApplyService(SyncSession s, SyncItem item)
    {
        SyncLink? link = s.GetLinkByCentralId(item.Id);
        if (LocalContent.ReadService(item) is not { } payload || (link is not null && link.Kind != ItemKinds.Service))
        {
            s.HoldPending(item.Id, JsonSerializer.Serialize(item, CentralJson.Options));
            return new Outcome(ItemKinds.Service) { Issues = [new SyncIssue(ItemKinds.Service, item.Name, "The server's data for this service cannot be read.")] };
        }

        Service? existing = link is null ? null : s.GetService(LocalContent.Id(link.LocalKey));
        bool changedHere = existing is not null && LocalContent.ServiceHash(existing) != link!.ContentHash;

        if (payload.Status != ServiceStatus.Ready)
        {
            s.DeletePending(item.Id);
            if (link is null || changedHere)
            {
                return link is not null && existing is not null
                    ? new Outcome(ItemKinds.Service)
                    {
                        Issues = [new SyncIssue(ItemKinds.Service, existing.Name, "Back to draft on the server, but kept here because it was changed on this computer.")],
                    }
                    : new Outcome(ItemKinds.Service);
            }

            s.DeleteLink(link.Kind, link.LocalKey);
            if (existing is null)
            {
                return new Outcome(ItemKinds.Service);
            }

            s.DeleteService(existing.Id);
            return new Outcome(ItemKinds.Service, Change.Deleted) { ServiceId = existing.Id };
        }

        var issues = new List<SyncIssue>();
        var missing = new Dictionary<Guid, string>();
        Service incoming = BuildService(s, payload, existing?.Id ?? 0, issues, missing);
        string hash = LocalContent.ServiceHash(incoming);
        if (link is not null && link.Revision == item.Revision && (existing is null || changedHere))
        {
            s.DeletePending(item.Id); // deleted or changed here, unchanged there: the local one stays as it is
            return new Outcome(ItemKinds.Service);
        }

        if (missing.Count > 0)
        {
            // Something this service shows is not here (yet): build it again at the next run.
            s.PutPending(item.Id, JsonSerializer.Serialize(item, CentralJson.Options));
        }
        else
        {
            s.DeletePending(item.Id);
        }

        // The link remembers which entry shows which media item, for files that several media items share.
        string shown = JsonSerializer.Serialize(payload.Entries.Where(e => e.MediaId is not null).GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First().MediaId!.Value));
        SyncLink Link(long id, string contentHash) => new(ItemKinds.Service, LocalContent.Id(id), item.Id, item.Revision, contentHash, shown);

        if (existing is null)
        {
            long id = s.SaveService(incoming);
            s.UpsertLink(Link(id, hash));
            return new Outcome(ItemKinds.Service, Change.Added) { Issues = issues, ServiceId = id };
        }

        if (LocalContent.ServiceHash(existing) == hash || hash == link!.ContentHash)
        {
            s.UpsertLink(Link(existing.Id, hash));
            return new Outcome(ItemKinds.Service) { Issues = issues };
        }

        LocalCopy? copy = null;
        if (changedHere)
        {
            string name = existing.Name + CopySuffix;
            long copyId = s.SaveService(existing with { Id = 0, Name = name });
            s.SetLocalOnly(ItemKinds.Service, LocalContent.Id(copyId), LocalContent.ServiceHash(s.GetService(copyId)!));
            copy = new LocalCopy(existing.Name, name);
        }

        s.SaveService(incoming);
        s.UpsertLink(Link(existing.Id, hash));
        return new Outcome(ItemKinds.Service, Change.Updated) { Copy = copy, Issues = issues, ServiceId = existing.Id };
    }

    /// <summary>The local form of a central service: central ids become local ids and file paths.</summary>
    private Service BuildService(SyncSession s, ServicePayload payload, long localId, List<SyncIssue> issues, Dictionary<Guid, string> missing)
    {
        var items = new List<ServiceItem>(payload.Entries.Count);

        long? Local(Guid? central, string kind)
        {
            if (central is not { } g)
            {
                return null;
            }

            if (s.GetLinkByCentralId(g) is { } l && l.Kind == kind)
            {
                long id = LocalContent.Id(l.LocalKey);
                if (kind == ItemKinds.Song ? s.GetSong(id) is not null : s.GetTheme(id) is not null)
                {
                    return id;
                }
            }

            missing[g] = kind;
            return null;
        }

        void Skip(string reason) => issues.Add(new SyncIssue(ItemKinds.Service, payload.Name, reason));

        long? defaultTheme = Local(payload.DefaultThemeId, ItemKinds.Theme);
        foreach (ServiceEntry entry in payload.Entries)
        {
            long? theme = Local(entry.ThemeId, ItemKinds.Theme) ?? defaultTheme;
            ServiceItem? built = null;
            switch (entry.Kind)
            {
                case ServiceEntryKind.Song:
                    if (Local(entry.SongId, ItemKinds.Song) is { } song)
                    {
                        built = new SongItem(song, entry.Arrangement);
                    }
                    else
                    {
                        Skip("A song of this service is not on this computer; it was left out.");
                    }

                    break;
                case ServiceEntryKind.Bible:
                    if (string.IsNullOrWhiteSpace(entry.TranslationId) || string.IsNullOrWhiteSpace(entry.Reference))
                    {
                        Skip("A reading without translation or reference was left out.");
                    }
                    else if (BibleReference.TryParse(entry.Reference, out BibleReference? reference))
                    {
                        built = new BiblePassageItem(entry.TranslationId, reference);
                    }
                    else
                    {
                        built = new TextSlidesItem(entry.Reference, [entry.Reference]);
                        Skip($"The reference \"{entry.Reference}\" was not understood; it became a text slide.");
                    }

                    break;
                case ServiceEntryKind.Text:
                    built = new TextSlidesItem(entry.Title ?? string.Empty, entry.Slides);
                    break;
                case ServiceEntryKind.Media:
                    SyncLink? link = entry.MediaId is { } m ? s.GetLinkByCentralId(m) : null;
                    string? path = entry.MediaId is { } id ? MediaPath(s, id) : null;
                    if (path is null)
                    {
                        if (entry.MediaId is { } gone)
                        {
                            missing[gone] = ItemKinds.Media;
                        }

                        Skip("A media file of this service is not on this computer; it was left out.");
                    }
                    else if (!IsImage(link!, path))
                    {
                        Skip("Only pictures can be shown in this version; another media item was left out.");
                    }
                    else
                    {
                        built = new ImageItem(path, entry.Title);
                    }

                    break;
                default:
                    Skip("An item of an unknown kind was left out.");
                    break;
            }

            if (built is not null)
            {
                items.Add(built with { Id = entry.Id, ThemeId = theme });
            }
        }

        return new Service { Id = localId, Name = payload.Name, Date = payload.Date, Items = items };
    }

    private static Dictionary<string, Guid> MediaOfEntries(SyncLink? link)
    {
        try
        {
            return link?.BlobHash is { } json ? JsonSerializer.Deserialize<Dictionary<string, Guid>>(json) ?? [] : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Whether a downloaded media file is a picture the application can show, by its extension.</summary>
    private static bool IsImage(SyncLink link, string path) =>
        link.Kind == ItemKinds.Media && Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp";

    // ------------------------------------------------------------------ deletions

    private Outcome ApplyDeletion(SyncSession s, SyncItem item)
    {
        SyncLink? link = s.GetLinkByCentralId(item.Id);
        if (link is null || link.Kind != item.Kind)
        {
            return new Outcome(item.Kind);
        }

        return link.Kind switch
        {
            ItemKinds.Song => DeleteSong(s, link),
            ItemKinds.Theme => DeleteTheme(s, link),
            ItemKinds.Service => DeleteService(s, link),
            ItemKinds.Media => DeleteMedia(s, link),
            _ => DeleteBible(s, link),
        };
    }

    private static Outcome Kept(string kind, string name, string reason) =>
        new(kind) { Issues = [new SyncIssue(kind, name, "Deleted on the server, but kept here because " + reason + ".")] };

    private static Outcome DeleteSong(SyncSession s, SyncLink link)
    {
        s.DeleteLink(link.Kind, link.LocalKey);
        long id = LocalContent.Id(link.LocalKey);
        if (s.GetSong(id) is not { } song)
        {
            return new Outcome(link.Kind);
        }

        string hash = LocalContent.SongHash(song);
        Service? user = s.ListServices().FirstOrDefault(x => x.Items.OfType<SongItem>().Any(i => i.SongId == id));
        string? reason = user is not null ? $"it is used in service \"{user.Name}\"" : hash != link.ContentHash ? "it was changed on this computer" : null;
        if (reason is not null)
        {
            s.SetLocalOnly(link.Kind, link.LocalKey, hash);
            return Kept(link.Kind, song.Title, reason);
        }

        s.DeleteSong(id);
        return new Outcome(link.Kind, Change.Deleted);
    }

    private Outcome DeleteTheme(SyncSession s, SyncLink link)
    {
        long id = LocalContent.Id(link.LocalKey);
        if (s.GetTheme(id) is not { } theme)
        {
            s.DeleteLink(link.Kind, link.LocalKey);
            return new Outcome(link.Kind);
        }

        string hash = LocalContent.ThemeHash(s, _media, theme, link);
        s.DeleteLink(link.Kind, link.LocalKey);
        Service? user = s.ListServices().FirstOrDefault(x => x.Items.Any(i => i.ThemeId == id));
        string? reason = s.DefaultThemeId() == id || s.IsKindDefaultTheme(id) || s.ListThemes().Count <= 1 ? "it is the default theme"
            : user is not null ? $"it is used in service \"{user.Name}\""
            : hash != link.ContentHash ? "it was changed on this computer"
            : null;
        if (reason is not null)
        {
            s.SetLocalOnly(link.Kind, link.LocalKey, LocalContent.ThemeHash(s, _media, theme, null));
            return Kept(link.Kind, theme.Name, reason);
        }

        s.DeleteTheme(id);
        return new Outcome(link.Kind, Change.Deleted);
    }

    private static Outcome DeleteService(SyncSession s, SyncLink link)
    {
        s.DeleteLink(link.Kind, link.LocalKey);
        if (s.GetService(LocalContent.Id(link.LocalKey)) is not { } service)
        {
            return new Outcome(link.Kind);
        }

        if (LocalContent.ServiceHash(service) != link.ContentHash)
        {
            return Kept(link.Kind, service.Name, "it was changed on this computer");
        }

        s.DeleteService(service.Id);
        return new Outcome(link.Kind, Change.Deleted) { ServiceId = service.Id };
    }

    private Outcome DeleteMedia(SyncSession s, SyncLink link)
    {
        string relative = MediaFolder.PathOfKey(link.LocalKey);
        string path = _media.Absolute(relative);

        // Themes that were unchanged stay unchanged, although their background is no central media any more.
        var unchanged = s.ListThemes()
            .Where(t => MediaFolder.SamePath(t.BackgroundImagePath, path))
            .Select(t => (Theme: t, Link: s.GetLink(ItemKinds.Theme, LocalContent.Id(t.Id))))
            .Where(x => x.Link is not null && x.Link.ContentHash == LocalContent.ThemeHash(s, _media, x.Theme, x.Link))
            .ToList();
        // The same for themes kept after a deletion on the server: they must not be sent back now.
        var localOnly = s.ListThemes()
            .Where(t => MediaFolder.SamePath(t.BackgroundImagePath, path) && s.GetLocalOnly(ItemKinds.Theme, LocalContent.Id(t.Id)) == LocalContent.ThemeHash(s, _media, t, null))
            .ToList();
        s.DeleteLink(link.Kind, link.LocalKey);
        foreach ((Theme theme, SyncLink? themeLink) in unchanged)
        {
            s.UpsertLink(themeLink! with { ContentHash = LocalContent.ThemeHash(s, _media, theme, themeLink) });
        }

        foreach (Theme theme in localOnly)
        {
            s.SetLocalOnly(ItemKinds.Theme, LocalContent.Id(theme.Id), LocalContent.ThemeHash(s, _media, theme, null));
        }

        bool used = !IsUsedByOtherMedia(s, relative)
            && (s.ListThemes().Any(t => MediaFolder.SamePath(t.BackgroundImagePath, path) || ThemeLayout.AllBlocks(t).Any(b => MediaFolder.SamePath(b.ImagePath, path)))
                || s.ListServices().Any(x => x.Items.OfType<ImageItem>().Any(i => MediaFolder.SamePath(i.Path, path))));
        AddObsolete(s, relative); // removed by the clean-up of a later run, when nothing shows it
        return used
            ? Kept(link.Kind, Path.GetFileName(path), "a theme or service on this computer still shows it")
            : new Outcome(link.Kind, Change.Deleted);
    }

    private static Outcome DeleteBible(SyncSession s, SyncLink link)
    {
        s.DeleteLink(link.Kind, link.LocalKey);
        if (UsedBy(s, link.LocalKey) is { } user)
        {
            return Kept(link.Kind, link.LocalKey, $"it is used in service \"{user.Name}\"");
        }

        return new Outcome(ItemKinds.Bible, s.DeleteBible(link.LocalKey) ? Change.Deleted : Change.None);
    }

    /// <summary>A stored service that reads from this translation, or null.</summary>
    private static Service? UsedBy(SyncSession s, string translationId) =>
        s.ListServices().FirstOrDefault(x => x.Items.OfType<BiblePassageItem>().Any(i => string.Equals(i.TranslationId, translationId, StringComparison.OrdinalIgnoreCase)));
}
