// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Pfc.Central.Contracts;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Sync;

/// <summary>Where the files of central media live: <c>central-media</c> next to the library file.</summary>
internal sealed class MediaFolder(string libraryPath)
{
    public string Root { get; } = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(libraryPath))!, "central-media");

    /// <summary>The relative path of a file: <c>ab/hash.ext</c>. The extension comes from the original name, letters and digits only.</summary>
    public static string Relative(string hash, string? fileName)
    {
        string ext = new(Path.GetExtension(fileName ?? string.Empty).Where(char.IsAsciiLetterOrDigit).Take(10).ToArray());
        return hash[..2] + "/" + hash + (ext.Length > 0 ? "." + ext.ToLowerInvariant() : string.Empty);
    }

    /// <summary>The relative path in a media link key (two items with the same file have keys <c>path|id</c>).</summary>
    public static string PathOfKey(string localKey) => localKey.Split('|')[0];

    /// <summary>How file paths are compared on this system.</summary>
    public static StringComparer PathComparer { get; } = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static bool SamePath(string? a, string? b) => a is not null && b is not null && PathComparer.Equals(a, b);

    public string Absolute(string relative) => Path.GetFullPath(Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>The relative form of a path inside the folder, or null.</summary>
    public string? RelativeOf(string absolute)
    {
        string relative = Path.GetRelativePath(Root, Path.GetFullPath(absolute));
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? null : relative.Replace('\\', '/');
    }
}

/// <summary>Content hashes of local items, computed over the same payload that would be pushed.</summary>
internal static class LocalContent
{
    /// <summary>Marks a theme reference to a background that is not downloaded yet.</summary>
    public const string PendingPrefix = "pending:";

    public static string DefaultThemeHash { get; } = CentralJson.ContentHash(ItemKinds.Theme, ThemePayload.From(Theme.Default, null), null);

    public static string SongHash(Song song) => CentralJson.ContentHash(ItemKinds.Song, SongPayload.From(song));

    public static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);

    public static long Id(string key) => long.Parse(key, NumberStyles.None, CultureInfo.InvariantCulture);

    public static Guid? ReferenceId(string? reference) =>
        Guid.TryParse(reference?.StartsWith(PendingPrefix, StringComparison.Ordinal) == true ? reference[PendingPrefix.Length..] : reference, out Guid g) ? g : null;

    /// <summary>
    /// The central media item behind a theme's background, or null. A background that is still to be downloaded keeps its id; the
    /// id recorded in the theme's link wins when several media items share one file.
    /// </summary>
    public static Guid? BackgroundMediaId(SyncSession s, MediaFolder media, Theme theme, SyncLink? themeLink)
    {
        Guid? recorded = ReferenceId(themeLink?.BlobHash);
        if (theme.BackgroundImagePath is null)
        {
            return themeLink?.BlobHash?.StartsWith(PendingPrefix, StringComparison.Ordinal) == true ? recorded : null;
        }

        if (media.RelativeOf(theme.BackgroundImagePath) is not { } relative)
        {
            return null;
        }

        if (recorded is { } r && s.GetLinkByCentralId(r) is { Kind: ItemKinds.Media } link && MediaFolder.SamePath(MediaFolder.PathOfKey(link.LocalKey), relative))
        {
            return r;
        }

        // Two media items with the same file: the second one has the key "path|id".
        return (s.GetLink(ItemKinds.Media, relative)
            ?? s.ListLinks(ItemKinds.Media).FirstOrDefault(l => MediaFolder.SamePath(MediaFolder.PathOfKey(l.LocalKey), relative)))?.CentralId;
    }

    public static string ThemeHash(SyncSession s, MediaFolder media, Theme theme, SyncLink? themeLink)
    {
        Guid? id = BackgroundMediaId(s, media, theme, themeLink);
        // A background file that is no central media must still count as a change.
        string? local = id is null && theme.BackgroundImagePath is { } p ? "local:" + p : null;
        return CentralJson.ContentHash(ItemKinds.Theme, ThemePayload.From(theme, id), local);
    }

    // Items are written by their runtime type: the camel-case "kind" property would clash with the discriminator of the base type.
    public static string ServiceHash(Service service) =>
        CentralJson.ContentHash(ItemKinds.Service, new { service.Name, service.Date, Items = service.Items.Cast<object>().ToArray() });

    public static SongPayload? ReadSong(SyncItem item) =>
        CentralJson.Read<SongPayload>(item.Payload) is { Title: not null, Authors: not null, Sections: not null, Arrangements: not null } p
        && p.Sections.All(x => x?.Lines is not null) && p.Arrangements.All(a => a?.Name is not null && a.SectionLabels is not null)
            ? p : null;

    public static ThemePayload? ReadTheme(SyncItem item) =>
        CentralJson.Read<ThemePayload>(item.Payload) is { Theme: { Name: not null, Text: not null, FooterStyle: not null, Margins: not null } } p
        && ThemeLayout.AreValid(p.Theme.Blocks) && ThemeLayout.AreValid(p.Theme.TitleBlocks) ? p : null;

    public static BiblePayload? ReadBible(SyncItem item) =>
        CentralJson.Read<BiblePayload>(item.Payload) is { Format: BiblePayload.ZefaniaXml } p && !string.IsNullOrWhiteSpace(p.TranslationId) ? p : null;

    public static MediaPayload? ReadMedia(SyncItem item) =>
        CentralJson.Read<MediaPayload>(item.Payload) is { FileName: not null, MediaType: not null } p ? p : null;

    public static ServicePayload? ReadService(SyncItem item) =>
        CentralJson.Read<ServicePayload>(item.Payload) is { Name: not null, Entries: not null } p && p.Entries.All(e => e?.Id is not null && e.Slides is not null) ? p : null;
}
