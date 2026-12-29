// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using Pfc.Central.Contracts;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Sync;

/// <summary>What a guarded save did.</summary>
/// <param name="Id">Local id of the item that was written.</param>
/// <param name="Name">Its name or title.</param>
/// <param name="SavedAsCopy">True when the stored item had changed (or was gone) and the edit became a local copy.</param>
public sealed record LocalSave(long Id, string Name, bool SavedAsCopy);

/// <summary>
/// Saves of items that were loaded into an editor. A sync may change the library while the editor is open: the edit then never
/// overwrites what is stored, it becomes "name (local copy)", which sync does not send while it is unchanged.
/// </summary>
public static class LocalEdits
{
    /// <summary>Added to the name of a local copy.</summary>
    public const string CopySuffix = " (local copy)";

    private static string CopyName(string name) => name.EndsWith(CopySuffix, StringComparison.Ordinal) ? name : name + CopySuffix;

    private static bool Same<T>(T a, T b) => JsonSerializer.Serialize(a) == JsonSerializer.Serialize(b);

    /// <summary>True when two services have the same content.</summary>
    public static bool SameService(Service a, Service b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return LocalContent.ServiceHash(a) == LocalContent.ServiceHash(b);
    }

    /// <summary>Saves a song that was loaded as <paramref name="loaded"/> (null = a new song).</summary>
    public static async Task<LocalSave> SaveSongAsync(LibraryDatabase db, Song? loaded, Song edited, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(edited);
        if (loaded is null || loaded.Id == 0)
        {
            return new LocalSave(await db.Songs.SaveAsync(edited, cancellationToken).ConfigureAwait(false), edited.Title, false);
        }

        return await db.Sync.TransactionAsync(s =>
        {
            if (s.GetSong(loaded.Id) is { } stored && Same(stored, loaded))
            {
                return new LocalSave(s.SaveSong(edited), edited.Title, false);
            }

            string title = CopyName(edited.Title);
            long id = s.SaveSong(edited with { Id = 0, SourceKey = null, Title = title });
            s.SetLocalOnly(ItemKinds.Song, LocalContent.Id(id), LocalContent.SongHash(s.GetSong(id)!));
            return new LocalSave(id, title, true);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Saves a theme that was loaded as <paramref name="loaded"/> (id 0 = a new theme).</summary>
    public static Task<LocalSave> SaveThemeAsync(LibraryDatabase db, Theme loaded, Theme edited, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentNullException.ThrowIfNull(edited);
        var media = new MediaFolder(db.Path);
        return db.Sync.TransactionAsync(s =>
        {
            if (loaded.Id == 0)
            {
                return new LocalSave(s.SaveTheme(edited), edited.Name, false);
            }

            if (s.GetTheme(loaded.Id) is { } stored)
            {
                Func<Theme, Theme> adopted = Adopted(loaded, stored);
                if (Same(stored, adopted(loaded)))
                {
                    return new LocalSave(s.SaveTheme(adopted(edited)), edited.Name, false);
                }
            }

            string name = CopyName(edited.Name);
            long id = s.SaveTheme(edited with { Id = 0, Name = name });
            s.SetLocalOnly(ItemKinds.Theme, LocalContent.Id(id), LocalContent.ThemeHash(s, media, s.GetTheme(id)!, null));
            return new LocalSave(id, name, true);
        }, cancellationToken);
    }

    /// <summary>
    /// A sync that sent the theme replaced the pictures that were chosen on this computer by their copies in the media folder. That is no
    /// change of the theme. Returns what does the same to another version of the theme.
    /// </summary>
    private static Func<Theme, Theme> Adopted(Theme loaded, Theme stored)
    {
        // A copy is named after the bytes of the file, so another picture with this name does not exist.
        static bool IsCopy(string? copy, string path)
        {
            if (copy is null || copy == path || !File.Exists(path))
            {
                return false;
            }

            try
            {
                using FileStream stream = File.OpenRead(path);
                return Path.GetFileNameWithoutExtension(copy) == Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false; // not certain: the edit becomes a copy
            }
        }

        var copies = new Dictionary<string, (string Path, Guid? Media)>(StringComparer.Ordinal);
        foreach (ThemeBlock block in ThemeLayout.AllBlocks(loaded).Where(b => b is { MediaId: null, ImagePath: not null }))
        {
            if (ThemeLayout.AllBlocks(stored).FirstOrDefault(b => b.Id == block.Id) is { MediaId: not null } now && (now.ImagePath == block.ImagePath || IsCopy(now.ImagePath, block.ImagePath!)))
            {
                copies[block.ImagePath!] = (now.ImagePath!, now.MediaId);
            }
        }

        string? background = loaded.BackgroundImagePath is { } path && IsCopy(stored.BackgroundImagePath, path) ? path : null;
        return theme => ThemeLayout.MapBlocks(
            background is not null && theme.BackgroundImagePath == background ? theme with { BackgroundImagePath = stored.BackgroundImagePath } : theme,
            b => b is { MediaId: null, ImagePath: { } file } && copies.TryGetValue(file, out var copy) ? b with { ImagePath = copy.Path, MediaId = copy.Media } : b);
    }

    /// <summary>Saves a service that was loaded (or last saved) as <paramref name="loaded"/>; returns the service as written.</summary>
    public static Task<(Service Service, bool SavedAsCopy)> SaveServiceAsync(LibraryDatabase db, Service loaded, Service edited, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentNullException.ThrowIfNull(edited);
        return db.Sync.TransactionAsync(s =>
        {
            if (s.GetService(loaded.Id) is { } stored && SameService(stored, loaded))
            {
                s.SaveService(edited);
                return (edited, false);
            }

            Service copy = edited with { Id = 0, Name = CopyName(edited.Name) };
            copy = copy with { Id = s.SaveService(copy) };
            s.SetLocalOnly(ItemKinds.Service, LocalContent.Id(copy.Id), LocalContent.ServiceHash(s.GetService(copy.Id)!));
            return (copy, true);
        }, cancellationToken);
    }
}
