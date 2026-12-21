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

        run.Count(ItemKinds.Theme, updated: await ResolveBackgroundsAsync(run.Token).ConfigureAwait(false));

        foreach (SyncItem item in pending.Where(p => !p.Deleted && p.Kind == ItemKinds.Service))
        {
            run.Add(await _db.Sync.TransactionAsync(s => ApplyService(s, item), run.Token).ConfigureAwait(false));
            run.Report("resolve", ++done);
        }

        foreach (SyncItem item in pending.Where(p => p.Deleted).OrderBy(p => Array.IndexOf(DeletionOrder, p.Kind)).ThenBy(p => p.Revision))
        {
            Outcome outcome = await _db.Sync.TransactionAsync(s =>
            {
                Outcome o = ApplyDeletion(s, item);
                s.DeletePending(item.Id);
                return o;
            }, run.Token).ConfigureAwait(false);
            run.Add(outcome);
            await DeleteIfUnusedAsync(outcome.ObsoleteFile, run.Token).ConfigureAwait(false);
            run.Report("resolve", ++done);
        }
    }

    /// <summary>Themes whose background arrived after the theme itself.</summary>
    private Task<int> ResolveBackgroundsAsync(CancellationToken ct) =>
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

            return count;
        }, ct);

    // ------------------------------------------------------------------ services

    private Outcome ApplyService(SyncSession s, SyncItem item)
    {
        SyncLink? link = s.GetLinkByCentralId(item.Id);
        if (LocalContent.ReadService(item) is not { } payload || (link is not null && link.Kind != ItemKinds.Service))
        {
            s.DeletePending(item.Id);
            return new Outcome(ItemKinds.Service) { Issues = [new SyncIssue(ItemKinds.Service, item.Name, "The server's data for this service cannot be read.")] };
        }

        Service? existing = link is null ? null : s.GetService(LocalContent.Id(link.LocalKey));
        bool changedHere = existing is not null && LocalContent.ServiceHash(existing) != link!.ContentHash;

        if (payload.Status != ServiceStatus.Ready)
        {
            s.DeletePending(item.Id);
            if (link is null || changedHere)
            {
                return new Outcome(ItemKinds.Service);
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
        bool waiting = false;
        Service incoming = BuildService(s, payload, existing?.Id ?? 0, issues, ref waiting);
        string hash = LocalContent.ServiceHash(incoming);
        if (waiting)
        {
            // Something this service shows could not be downloaded yet: build it again at the next run.
            s.PutPending(item.Id, JsonSerializer.Serialize(item, CentralJson.Options));
        }
        else
        {
            s.DeletePending(item.Id);
        }

        SyncLink Link(long id, string contentHash) => new(ItemKinds.Service, LocalContent.Id(id), item.Id, item.Revision, contentHash);

        if (existing is null)
        {
            if (link is not null && link.Revision == item.Revision)
            {
                return new Outcome(ItemKinds.Service); // deleted here, unchanged there
            }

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
            if (link.Revision == item.Revision)
            {
                return new Outcome(ItemKinds.Service);
            }

            string name = existing.Name + CopySuffix;
            long copyId = s.SaveService(existing with { Id = 0, Name = name });
            copy = new LocalCopy(LocalContent.Id(copyId), existing.Name, name);
        }

        s.SaveService(incoming);
        s.UpsertLink(Link(existing.Id, hash));
        return new Outcome(ItemKinds.Service, Change.Updated) { Copy = copy, Issues = issues, ServiceId = existing.Id };
    }

    /// <summary>The local form of a central service: central ids become local ids and file paths.</summary>
    private Service BuildService(SyncSession s, ServicePayload payload, long localId, List<SyncIssue> issues, ref bool waiting)
    {
        var items = new List<ServiceItem>(payload.Entries.Count);
        bool wait = false;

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

            wait |= s.IsPending(g);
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
                        wait |= entry.MediaId is { } missing && s.IsPending(missing);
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

        waiting = wait;
        return new Service { Id = localId, Name = payload.Name, Date = payload.Date, Items = items };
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
        string? reason = s.DefaultThemeId() == id || s.ListThemes().Count <= 1 ? "it is the default theme"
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
            .Where(t => t.BackgroundImagePath == path)
            .Select(t => (Theme: t, Link: s.GetLink(ItemKinds.Theme, LocalContent.Id(t.Id))))
            .Where(x => x.Link is not null && x.Link.ContentHash == LocalContent.ThemeHash(s, _media, x.Theme, x.Link))
            .ToList();
        // The same for themes kept after a deletion on the server: they must not be sent back now.
        var localOnly = s.ListThemes()
            .Where(t => t.BackgroundImagePath == path && s.GetLocalOnly(ItemKinds.Theme, LocalContent.Id(t.Id)) == LocalContent.ThemeHash(s, _media, t, null))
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
            && (s.ListThemes().Any(t => t.BackgroundImagePath == path) || s.ListServices().Any(x => x.Items.OfType<ImageItem>().Any(i => i.Path == path)));
        return used
            ? Kept(link.Kind, Path.GetFileName(path), "a theme or service on this computer still shows it")
            : new Outcome(link.Kind, Change.Deleted) { ObsoleteFile = relative };
    }

    private static Outcome DeleteBible(SyncSession s, SyncLink link)
    {
        s.DeleteLink(link.Kind, link.LocalKey);
        return new Outcome(ItemKinds.Bible, s.DeleteBible(link.LocalKey) ? Change.Deleted : Change.None);
    }
}
