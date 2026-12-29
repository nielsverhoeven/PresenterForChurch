// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;
using Pfc.Central.Contracts;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Sync;

/// <summary>
/// Push. The id of a new item is stored as a link with revision -1 before it is sent, so that a run that stops half-way sends the
/// same id again instead of making a second item. Deletions are never sent.
/// </summary>
public sealed partial class SyncEngine
{
    private const long Unconfirmed = -1;

    private sealed record Outgoing(PushItem Item, SyncLink Link, string Name);

    /// <summary>A picture to send: the background of a theme, or that of one of its blocks.</summary>
    private sealed record NewPicture(long ThemeId, string Name, string Path, string? BlockId = null, bool Quiet = false);

    private async Task PushAsync(ICentralApi api, ServerInfo info, Run run)
    {
        await AdoptPicturesAsync(info, run).ConfigureAwait(false);
        await PushMediaAsync(api, info, run).ConfigureAwait(false);

        List<Outgoing> outgoing = await _db.Sync.TransactionAsync(s => CollectThemesAndSongs(s, run), run.Token).ConfigureAwait(false);
        await SendAsync(api, outgoing, run).ConfigureAwait(false);
    }

    /// <summary>Whether a local theme or song differs from what the server has.</summary>
    private static bool NeedsPush(SyncSession s, string kind, string key, SyncLink? link, string hash) =>
        link is null ? s.GetLocalOnly(kind, key) != hash
        : link.Revision == Unconfirmed || link.ContentHash != hash
            // The pull is complete, so 0 means the server does not have it (reset, restored or another server).
            || (link.Revision == 0 && !s.IsPending(link.CentralId));

    /// <summary>
    /// A theme to send may show a picture that is not central media yet, behind the slide or in a block: it is copied into the media
    /// folder, linked as a new media item, and the theme then shows the copy.
    /// </summary>
    private async Task AdoptPicturesAsync(ServerInfo info, Run run)
    {
        List<NewPicture> found = await _db.Sync.TransactionAsync(s =>
        {
            var list = new List<NewPicture>();
            foreach (Theme theme in s.ListThemes())
            {
                string key = LocalContent.Id(theme.Id);
                SyncLink? link = s.GetLink(ItemKinds.Theme, key);
                bool changed = NeedsPush(s, ItemKinds.Theme, key, link, LocalContent.ThemeHash(s, _media, theme, link));
                if (theme.BackgroundImagePath is { } path && LocalContent.BackgroundMediaId(s, _media, theme, link) is null && changed)
                {
                    list.Add(new NewPicture(theme.Id, theme.Name, path));
                }

                // A file in a block does not show in the hash until it is central media.
                if (changed || link is not null)
                {
                    list.AddRange(ThemeLayout.AllBlocks(theme)
                        .Where(b => b is { Content: ThemeBlockContent.Picture, MediaId: null, ImagePath: not null })
                        .Select(b => new NewPicture(theme.Id, theme.Name, b.ImagePath!, b.Id, Quiet: !changed)));
                }
            }

            return list;
        }, run.Token).ConfigureAwait(false);

        foreach (NewPicture picture in found)
        {
            var file = new FileInfo(picture.Path);
            if (!file.Exists || file.Length > info.MaxBlobBytes)
            {
                // Said once, when the theme itself is sent.
                if (picture.Quiet)
                {
                    continue;
                }

                string what = picture.BlockId is null ? "Its background picture" : "A picture in one of its blocks";
                run.Skip(ItemKinds.Theme, picture.Name, what + (file.Exists ? " is too large for the server." : " does not exist."));
                continue;
            }

            string hash;
            await using (FileStream stream = OpenRead(picture.Path))
            {
                hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, run.Token).ConfigureAwait(false));
            }

            var payload = new MediaPayload { FileName = file.Name, MediaType = "image" };
            string relative = MediaFolder.Relative(hash, file.Name);
            string copy = _media.Absolute(relative);
            if (!File.Exists(copy))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                string temp = copy + "." + Guid.NewGuid().ToString("N") + ".part";
                await using (FileStream source = OpenRead(picture.Path))
                await using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    await source.CopyToAsync(target, run.Token).ConfigureAwait(false);
                }

                File.Move(temp, copy, overwrite: true);
            }

            await _db.Sync.TransactionAsync(s =>
            {
                if (s.GetTheme(picture.ThemeId) is not { } theme)
                {
                    return false;
                }

                bool Shows(ThemeBlock b) => b.Id == picture.BlockId && b.MediaId is null && b.ImagePath == picture.Path;
                if (picture.BlockId is null ? theme.BackgroundImagePath != picture.Path : !ThemeLayout.AllBlocks(theme).Any(Shows))
                {
                    return false;
                }

                SyncLink? link = s.GetLink(ItemKinds.Media, relative)
                    ?? s.ListLinks(ItemKinds.Media).FirstOrDefault(l => MediaFolder.SamePath(MediaFolder.PathOfKey(l.LocalKey), relative));
                if (link is null)
                {
                    link = new SyncLink(ItemKinds.Media, relative, Guid.NewGuid(), Unconfirmed, CentralJson.ContentHash(ItemKinds.Media, payload, hash), hash);
                    s.UpsertLink(link);
                }

                s.SaveTheme(picture.BlockId is null
                    ? theme with { BackgroundImagePath = copy }
                    : ThemeLayout.MapBlocks(theme, b => Shows(b) ? b with { ImagePath = copy, MediaId = link.CentralId } : b));
                return true;
            }, run.Token).ConfigureAwait(false);
        }
    }

    private static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);

    private async Task PushMediaAsync(ICentralApi api, ServerInfo info, Run run)
    {
        IReadOnlyList<SyncLink> links = await _db.Sync.ListAsync(ItemKinds.Media, run.Token).ConfigureAwait(false);
        var outgoing = new List<Outgoing>();
        foreach (SyncLink link in links.Where(l => l.Revision is Unconfirmed or 0 && l.BlobHash is not null))
        {
            if (link.Revision == 0 && await _db.Sync.TransactionAsync(s => s.IsPending(link.CentralId), run.Token).ConfigureAwait(false))
            {
                continue;
            }

            string path = _media.Absolute(MediaFolder.PathOfKey(link.LocalKey));
            string name = Path.GetFileName(path);
            if (!File.Exists(path))
            {
                run.Skip(ItemKinds.Media, name, "The file does not exist.");
                continue;
            }

            try
            {
                await using FileStream stream = OpenRead(path);
                await api.UploadBlobAsync(link.BlobHash!, stream, ContentTypeOf(path), run.Token).ConfigureAwait(false);
            }
            catch (CentralApiException ex) when (ex.ConcernsOneItem)
            {
                run.Skip(ItemKinds.Media, name, ex.Message);
                continue;
            }

            string type = ContentTypeOf(path);
            var payload = new MediaPayload
            {
                FileName = name,
                MediaType = type.StartsWith("image/", StringComparison.Ordinal) ? "image"
                    : type.StartsWith("video/", StringComparison.Ordinal) ? "video"
                    : type.StartsWith("audio/", StringComparison.Ordinal) ? "audio" : "other",
            };
            outgoing.Add(new Outgoing(new PushItem(link.CentralId, ItemKinds.Media, 0, false, CentralJson.ToElement(payload), link.BlobHash), link, name));
        }

        await SendAsync(api, outgoing, run).ConfigureAwait(false);
    }

    private static string ContentTypeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".mp4" => "video/mp4",
        ".mov" => "video/quicktime",
        ".webm" => "video/webm",
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        _ => "application/octet-stream",
    };

    private List<Outgoing> CollectThemesAndSongs(SyncSession s, Run run)
    {
        var list = new List<Outgoing>();

        void Add(string kind, string key, SyncLink? link, string hash, string? reference, System.Text.Json.JsonElement payload, string name)
        {
            if (!NeedsPush(s, kind, key, link, hash))
            {
                return;
            }

            if (link is null)
            {
                link = new SyncLink(kind, key, Guid.NewGuid(), Unconfirmed, hash, reference);
                s.UpsertLink(link);
            }

            // Remembered before sending: when the answer is lost, the item coming back is recognised as our own.
            s.UpsertLink(link with { SentHash = hash });
            long baseRevision = Math.Max(0, link.Revision);
            list.Add(new Outgoing(new PushItem(link.CentralId, kind, baseRevision, false, payload), link with { ContentHash = hash, BlobHash = reference, SentHash = null }, name));
        }

        foreach (Theme theme in s.ListThemes())
        {
            string key = LocalContent.Id(theme.Id);
            SyncLink? link = s.GetLink(ItemKinds.Theme, key);
            // Every computer has its own copy of the built-in theme; sending it would give the server one per computer.
            if (link is null && theme.BackgroundImagePath is null && LocalContent.ThemeHash(s, _media, theme, null) == LocalContent.DefaultThemeHash)
            {
                continue;
            }

            Guid? media = LocalContent.BackgroundMediaId(s, _media, theme, link);
            if (theme.BackgroundImagePath is not null && media is null)
            {
                continue; // its picture could not be sent (reported)
            }

            // A background that is still to be downloaded stays marked as such.
            string? reference = media is null ? null : (theme.BackgroundImagePath is null ? LocalContent.PendingPrefix : string.Empty) + media.Value.ToString("D");
            Add(ItemKinds.Theme, key, link, LocalContent.ThemeHash(s, _media, theme, link), reference,
                CentralJson.ToElement(ThemePayload.From(theme, media)), theme.Name);
        }

        foreach (Song song in s.ListSongs())
        {
            string key = LocalContent.Id(song.Id);
            Add(ItemKinds.Song, key, s.GetLink(ItemKinds.Song, key), LocalContent.SongHash(song), null, CentralJson.ToElement(SongPayload.From(song)), song.Title);
        }

        return list;
    }

    private async Task SendAsync(ICentralApi api, List<Outgoing> outgoing, Run run)
    {
        int done = 0;
        foreach (Outgoing[] batch in outgoing.Chunk(SyncProtocol.MaxPushItems))
        {
            PushResponse response = await api.PushAsync(new PushRequest(batch.Select(o => o.Item).ToList(), KnowsBlockPictures: true), run.Token).ConfigureAwait(false);
            var sent = batch.ToDictionary(o => o.Item.Id);
            foreach (PushResult result in response.Results)
            {
                if (!sent.TryGetValue(result.Id, out Outgoing? o))
                {
                    continue;
                }

                await HandleResultAsync(api, o, result, run).ConfigureAwait(false);
                run.Report("push", ++done);
            }
        }
    }

    private async Task HandleResultAsync(ICentralApi api, Outgoing o, PushResult result, Run run)
    {
        switch (result.Status)
        {
            case PushStatus.Accepted:
            case PushStatus.Unchanged:
                await _db.Sync.UpsertAsync(o.Link with { Revision = result.Revision }, run.Token).ConfigureAwait(false);
                if (result.Status == PushStatus.Accepted)
                {
                    run.Count(o.Link.Kind, pushed: 1);
                }

                break;
            case PushStatus.Conflict when result.Current is { Deleted: false } current && current.Kind == o.Link.Kind:
                await ApplyItemAsync(api, current, run, forceConflict: true).ConfigureAwait(false);
                break;
            case PushStatus.Conflict when result.Current is { Deleted: true } gone:
                run.Add(await _db.Sync.TransactionAsync(s => ApplyDeletion(s, gone), run.Token).ConfigureAwait(false));
                break;
            case PushStatus.Rejected when result.Code == ErrorCodes.NotFound && o.Item.BaseRevision > 0:
                await _db.Sync.UpsertAsync(o.Link with { Revision = 0 }, run.Token).ConfigureAwait(false);
                run.Skip(o.Link.Kind, o.Name, "The server no longer has it; it is sent as new at the next sync.");
                break;
            default:
                run.Skip(o.Link.Kind, o.Name, "The server did not accept it: " + (result.Message ?? result.Code ?? "no reason given"));
                if (o.Link.Revision == Unconfirmed)
                {
                    await _db.Sync.TransactionAsync(s =>
                    {
                        s.DeleteLink(o.Link.Kind, o.Link.LocalKey);
                        // The blocks keep their file and offer it again at the next sync.
                        foreach (Theme theme in o.Link.Kind == ItemKinds.Media ? s.ListThemes() : [])
                        {
                            if (ThemeLayout.AllBlocks(theme).Any(b => b.MediaId == o.Link.CentralId))
                            {
                                s.SaveTheme(ThemeLayout.MapBlocks(theme, b => b.MediaId == o.Link.CentralId ? b with { MediaId = null } : b));
                            }
                        }

                        return true;
                    }, run.Token).ConfigureAwait(false);
                }

                break;
        }
    }
}
