// SPDX-License-Identifier: GPL-3.0-only
using System.Text.RegularExpressions;
using Pfc.Central.Contracts;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Sync;

/// <summary>
/// The files under <c>central-media</c>. Nothing is deleted while a run is going on: files that became obsolete are remembered and
/// removed at the start of a later run, when nothing shows them any more.
/// </summary>
public sealed partial class SyncEngine
{
    /// <summary>The application's setting for the logo picture (Pfc.App, which this module does not depend on).</summary>
    private const string LogoPathSetting = "outputs.logo_path";

    [GeneratedRegex(@"[\\/]central-media[\\/]([0-9a-f]{2})[\\/](\1[0-9a-f]{62}(?:\.[a-z0-9]{1,10})?)$", RegexOptions.CultureInvariant)]
    private static partial Regex CentralFile();

    private static List<string> ObsoleteFiles(SyncSession s) =>
        [.. (s.GetSetting(SyncSettingKeys.ObsoleteFiles) ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries)];

    private static void AddObsolete(SyncSession s, string relative)
    {
        List<string> list = ObsoleteFiles(s);
        if (!list.Contains(relative))
        {
            list.Add(relative);
            s.SetSetting(SyncSettingKeys.ObsoleteFiles, string.Join('\n', list));
        }
    }

    /// <summary>Removes what an interrupted transfer left behind and the obsolete files nothing shows any more.</summary>
    private async Task CleanUpFilesAsync(CancellationToken ct)
    {
        if (Directory.Exists(_media.Root))
        {
            foreach (string file in Directory.EnumerateFiles(_media.Root, "*", SearchOption.AllDirectories))
            {
                string name = Path.GetFileName(file);
                if (name.EndsWith(".part", StringComparison.Ordinal)
                    || (name.StartsWith("bible-", StringComparison.Ordinal) && name.EndsWith(".tmp", StringComparison.Ordinal)))
                {
                    TryDelete(file);
                }
            }
        }

        await _db.Sync.TransactionAsync(s =>
        {
            List<string> obsolete = ObsoleteFiles(s);
            if (obsolete.Count == 0)
            {
                return false;
            }

            var shown = new HashSet<string>(MediaFolder.PathComparer);
            void Shows(string? path)
            {
                if (!string.IsNullOrWhiteSpace(path))
                {
                    shown.Add(Path.GetFullPath(path));
                }
            }

            foreach (Theme theme in s.ListThemes())
            {
                Shows(theme.BackgroundImagePath);
                foreach (ThemeBlock block in ThemeLayout.AllBlocks(theme))
                {
                    Shows(block.ImagePath);
                }
            }

            foreach (ImageItem image in s.ListServices().SelectMany(x => x.Items.OfType<ImageItem>()))
            {
                Shows(image.Path);
            }

            Shows(s.GetSetting(LogoPathSetting));
            var left = new List<string>();
            foreach (string relative in obsolete)
            {
                string path = _media.Absolute(relative);
                if (IsUsedByOtherMedia(s, relative))
                {
                    continue; // a media item again
                }

                if (shown.Contains(path) || !TryDelete(path))
                {
                    left.Add(relative);
                }
            }

            s.SetSetting(SyncSettingKeys.ObsoleteFiles, string.Join('\n', left));
            return true;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>False when the file is still there because it cannot be deleted now.</summary>
    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The library folder was moved: stored paths into its former <c>central-media</c> point to the current one.</summary>
    private async Task RewriteMovedPathsAsync(Run run)
    {
        Outcome themes = await _db.Sync.TransactionAsync(s =>
        {
            var linked = s.ListLinks(ItemKinds.Media).Select(l => MediaFolder.PathOfKey(l.LocalKey)).ToHashSet(MediaFolder.PathComparer);
            string? Moved(string? path)
            {
                if (path is null || CentralFile().Match(path) is not { Success: true } match || _media.RelativeOf(path) is not null)
                {
                    return null;
                }

                string relative = match.Groups[1].Value + "/" + match.Groups[2].Value;
                string target = _media.Absolute(relative);
                return linked.Contains(relative) || File.Exists(target) || !File.Exists(path) ? target : null;
            }

            int count = 0;
            foreach (Theme theme in s.ListThemes())
            {
                Theme moved = ThemeLayout.MapBlocks(theme, b => Moved(b.ImagePath) is { } file ? b with { ImagePath = file } : b);
                if (Moved(theme.BackgroundImagePath) is { } target)
                {
                    moved = moved with { BackgroundImagePath = target };
                }

                if (ReferenceEquals(moved, theme))
                {
                    continue;
                }

                string key = LocalContent.Id(theme.Id);
                bool localOnly = s.GetLocalOnly(ItemKinds.Theme, key) == LocalContent.ThemeHash(s, _media, theme, null);
                s.SaveTheme(moved);
                if (localOnly)
                {
                    s.SetLocalOnly(ItemKinds.Theme, key, LocalContent.ThemeHash(s, _media, s.GetTheme(theme.Id)!, null));
                }

                count++;
            }

            var services = new List<long>();
            foreach (Service service in s.ListServices())
            {
                if (!service.Items.Any(i => i is ImageItem image && Moved(image.Path) is not null))
                {
                    continue;
                }

                Service next = service with
                {
                    Items = service.Items.Select(i => i is ImageItem image && Moved(image.Path) is { } target ? image with { Path = target } : i).ToList(),
                };
                SaveRewritten(s, service, next, s.GetLink(ItemKinds.Service, LocalContent.Id(service.Id)));
                services.Add(service.Id);
            }

            run.Count(ItemKinds.Service, updated: services.Count);
            run.Count(ItemKinds.Theme, updated: count);
            return new Outcome(ItemKinds.Theme) { ServiceIds = services };
        }, run.Token).ConfigureAwait(false);
        run.Add(themes);
    }

    /// <summary>Media files that are gone from disk are downloaded again.</summary>
    private async Task RestoreMissingMediaAsync(ICentralApi api, Run run)
    {
        IReadOnlyList<SyncLink> links = await _db.Sync.ListAsync(ItemKinds.Media, run.Token).ConfigureAwait(false);
        await FetchAsync(api, run, links.Where(l => l.Revision != Unconfirmed && !File.Exists(_media.Absolute(MediaFolder.PathOfKey(l.LocalKey))))
            .ToDictionary(l => l.CentralId, _ => ItemKinds.Media)).ConfigureAwait(false);
    }
}
