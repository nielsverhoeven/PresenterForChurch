// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Import;

/// <summary>A note about one item of one service. Never contains lyric or Bible text.</summary>
public sealed record ScheduleIssue(string Service, string Item, string Message);

/// <summary>The result for one legacy schedule file.</summary>
/// <param name="Name">Name of the PfC service.</param>
/// <param name="Date">Date of the service.</param>
/// <param name="Items">Number of PfC items.</param>
/// <param name="Created">True when the service is new, false when an earlier import was replaced (false on a dry run).</param>
public sealed record ImportedService(string Name, DateOnly Date, int Items, bool Created);

/// <summary>Counts and issues of the schedule part of an import.</summary>
public sealed record ScheduleImportResult
{
    /// <summary>Schedule files found.</summary>
    public int Files { get; init; }

    /// <summary>Services written (or, on a dry run, that would be written).</summary>
    public IReadOnlyList<ImportedService> Services { get; init; } = [];

    /// <summary>Schedule files that could not be read: file name and reason.</summary>
    public IReadOnlyList<(string File, string Reason)> Unreadable { get; init; } = [];

    /// <summary>Schedules in the old format (not supported).</summary>
    public int OldFormat { get; init; }

    /// <summary>Items that were imported differently than in the legacy system, or not at all.</summary>
    public IReadOnlyList<ScheduleIssue> Issues { get; init; } = [];

    /// <summary>Items per kind that were imported: song, reading, text, image.</summary>
    public IReadOnlyDictionary<string, int> ItemCounts { get; init; } = new Dictionary<string, int>();

    /// <summary>Items that were not imported at all.</summary>
    public int ItemsSkipped { get; init; }

    /// <summary>Image files copied into the media folder.</summary>
    public int ImagesCopied { get; init; }

    /// <summary>The media folder the images were copied into.</summary>
    public string? MediaDirectory { get; init; }
}

/// <summary>
/// Converts legacy schedules into PfC services. Songs are linked to the songs imported from the legacy library; readings
/// become Bible passages when the translation is loaded in PfC; custom slides become text slides and images.
/// </summary>
public static partial class ScheduleImport
{
    /// <summary>Name of the default media folder next to the library.</summary>
    public const string DefaultMediaFolder = "media";

    /// <summary>Prefix of the names of themes made for backgrounds of imported text slides.</summary>
    public const string BackgroundThemePrefix = "Imported background: ";

    // A picture covering at least this share of the slide counts as a full-slide picture.
    private const double FullScreenCoverage = 0.9;

    /// <summary>Imports the schedules found at <paramref name="source"/>.</summary>
    /// <param name="source">A schedule file or a folder that is searched recursively.</param>
    /// <param name="legacy">The legacy song library, to link songs by their item uid.</param>
    /// <param name="db">The PfC library; null on a dry run without a library.</param>
    /// <param name="mediaDirectory">Where images are copied to; required unless <paramref name="dryRun"/>.</param>
    /// <param name="dryRun">Read and report only.</param>
    /// <param name="language">Language of the notes and placeholder names (<see cref="UiLanguages"/>); unknown codes mean English.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public static async Task<ScheduleImportResult> RunAsync(string source, LegacyLibrary legacy, LibraryDatabase? db, string? mediaDirectory, bool dryRun,
        string language = UiLanguages.Default, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(legacy);
        if (!dryRun && (db is null || string.IsNullOrWhiteSpace(mediaDirectory)))
        {
            throw new ArgumentException("A library and a media folder are required unless this is a dry run.");
        }

        // Stored paths must not depend on the working directory of the import.
        mediaDirectory = string.IsNullOrWhiteSpace(mediaDirectory) ? null : Path.GetFullPath(mediaDirectory);

        (IReadOnlyList<string> files, IReadOnlyList<string> old) = LegacyScheduleReader.FindFiles(source, language);
        string T(string key, params object?[] args) => ImportText.Format(key, language, args);
        Dictionary<string, long> rowByUid = legacy.Songs.Where(s => !string.IsNullOrWhiteSpace(s.ItemUid))
            .GroupBy(s => s.ItemUid!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().RowId, StringComparer.OrdinalIgnoreCase);
        HashSet<long> legacyRows = legacy.Songs.Select(s => s.RowId).ToHashSet();
        var translations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var serviceIds = new HashSet<long>();
        if (db is not null)
        {
            foreach (Bible b in await db.Bibles.ListAsync(cancellationToken).ConfigureAwait(false))
            {
                translations[b.TranslationId] = b.TranslationId;
            }

            foreach (ServiceSummary s in await db.Services.ListAsync(cancellationToken).ConfigureAwait(false))
            {
                serviceIds.Add(s.Id);
            }
        }

        var songIds = new Dictionary<long, long?>();
        var backgroundThemes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (db is not null && !dryRun)
        {
            foreach (Theme th in await db.Themes.ListAsync(cancellationToken).ConfigureAwait(false))
            {
                if (th.Name.StartsWith(BackgroundThemePrefix, StringComparison.Ordinal) && th.BackgroundImagePath is { } bg)
                {
                    backgroundThemes.TryAdd(bg, th.Id);
                }
            }
        }

        var issues = new List<ScheduleIssue>();
        var unreadable = new List<(string, string)>();
        var services = new List<ImportedService>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int skipped = 0;
        int copied = 0;
        string common = CommonRoot(source);

        foreach (string file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LegacySchedule schedule;
            try
            {
                schedule = LegacyScheduleReader.Read(file, language);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                // The reader's own errors are already in the right language.
                string reason = ex is InvalidDataException ? ex.Message : T("Schedule.NotReadable", ex.Message);
                unreadable.Add((Path.GetRelativePath(common, file), reason));
                continue;
            }

            (string name, DateOnly date) = NameAndDate(file, common, language);
            string mediaFolder = mediaDirectory is null ? string.Empty : Path.Combine(mediaDirectory, MediaFolderName(file));
            var items = new List<ServiceItem>();
            var toCopy = new List<(string Entry, string Target)>();
            var targets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var usedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string TargetOf(string entry)
            {
                if (targets.TryGetValue(entry, out string? known))
                {
                    return known;
                }

                // Two entries whose names clean up to the same file name each get their own file.
                string fileName = SafeFileName(Path.GetFileName(entry));
                if (!usedTargets.Add(fileName))
                {
                    fileName = ShortHash(entry) + "-" + fileName;
                    usedTargets.Add(fileName);
                }

                string target = Path.Combine(mediaFolder, fileName);
                targets[entry] = target;
                toCopy.Add((entry, target));
                return target;
            }

            foreach (LegacyScheduleItem item in schedule.Items)
            {
                string title = item.Title.Length == 0 ? T("Schedule.UntitledItem") : item.Title;
                void Issue(string message) => issues.Add(new ScheduleIssue(name, Truncate(title), message));
                switch (item.Kind)
                {
                    case LegacyItemKind.Song:
                    {
                        long? songId = null;
                        if (item.ItemUid is not null && rowByUid.TryGetValue(item.ItemUid, out long row) && legacyRows.Contains(row))
                        {
                            if (!songIds.TryGetValue(row, out songId))
                            {
                                songId = db is null ? -1 : await db.Songs.FindIdBySourceKeyAsync(ImportService.SourcePrefix + row.ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
                                songIds[row] = songId;
                            }
                        }

                        if (songId is not null)
                        {
                            items.Add(new SongItem(songId.Value));
                            Count(counts, "song");
                        }
                        else if (TextSlides(title, item) is { } fallback)
                        {
                            items.Add(fallback);
                            Count(counts, "text");
                            Issue(T("Item.SongAsText"));
                        }
                        else
                        {
                            skipped++;
                            Issue(T("Item.SongMissing"));
                        }

                        break;
                    }

                    case LegacyItemKind.Scripture:
                    {
                        (string refText, string? translation) = LegacyScheduleReader.SplitScriptureTitle(title);
                        bool parsed = BibleReference.TryParse(refText, out BibleReference? reference);
                        string? id = translation is not null && translations.TryGetValue(translation, out string? t) ? t : null;
                        if (parsed && id is not null)
                        {
                            items.Add(new BiblePassageItem(id, reference!));
                            Count(counts, "reading");
                        }
                        else if (TextSlides(title, item) is { } fallback)
                        {
                            items.Add(fallback);
                            Count(counts, "text");
                            Issue(!parsed
                                ? T("Item.ReferenceNotRecognised")
                                : translation is null
                                    ? T("Item.NoTranslation")
                                    : T("Item.TranslationNotLoaded", translation));
                        }
                        else
                        {
                            skipped++;
                            Issue(T("Item.ReadingEmpty"));
                        }

                        break;
                    }

                    case LegacyItemKind.Presentation:
                    case LegacyItemKind.Image:
                    {
                        int before = items.Count;
                        var pending = new List<string>();
                        string? pendingBackground = null;
                        bool droppedImages = false;
                        async Task FlushTextAsync()
                        {
                            if (pending.Count == 0)
                            {
                                return;
                            }

                            long? themeId = null;
                            if (pendingBackground is not null && db is not null && !dryRun)
                            {
                                themeId = await BackgroundThemeAsync(db, pendingBackground, title, backgroundThemes, cancellationToken).ConfigureAwait(false);
                            }

                            items.Add(new TextSlidesItem(title, pending.ToArray()) { ThemeId = themeId });
                            Count(counts, "text");
                            pending.Clear();
                        }

                        int missingImages = item.Slides.Sum(x => x.MissingImages);
                        if (missingImages > 0)
                        {
                            Issue(T("Item.PicturesMissing", missingImages));
                        }

                        foreach (LegacySlide slide in item.Slides)
                        {
                            if (slide.Texts.Count > 0)
                            {
                                // A picture that fills the slide behind text becomes the background of the text slides.
                                LegacySlideImage? back = slide.Images.FirstOrDefault(i => i.Coverage >= FullScreenCoverage);
                                string? background = back is null ? null : TargetOf(back.Entry);
                                if (!string.Equals(background, pendingBackground, StringComparison.OrdinalIgnoreCase))
                                {
                                    await FlushTextAsync().ConfigureAwait(false);
                                    pendingBackground = background;
                                }

                                pending.Add(string.Join("\n", slide.Texts));
                                droppedImages |= slide.Images.Count > (back is null ? 0 : 1);
                            }
                            else if (slide.Images.Count > 0)
                            {
                                await FlushTextAsync().ConfigureAwait(false);
                                string target = TargetOf(slide.Images[0].Entry);
                                items.Add(new ImageItem(target, item.Kind == LegacyItemKind.Image ? title : $"{title} ({(items.Count - before + 1).ToString(CultureInfo.InvariantCulture)})"));
                                Count(counts, "image");
                                droppedImages |= slide.Images.Count > 1;
                            }
                        }

                        await FlushTextAsync().ConfigureAwait(false);
                        if (items.Count == before)
                        {
                            skipped++;
                            Issue(T("Item.Empty"));
                        }
                        else if (droppedImages)
                        {
                            Issue(T("Item.PicturesDropped"));
                        }

                        break;
                    }

                    case LegacyItemKind.Video:
                        skipped++;
                        Issue(T("Item.Video"));
                        break;
                    case LegacyItemKind.SlideShow:
                        skipped++;
                        Issue(T("Item.SlideShow"));
                        break;
                    default:
                        skipped++;
                        Issue(T("Item.Unsupported", item.Type));
                        break;
                }
            }

            bool created = true;
            if (!dryRun)
            {
                try
                {
                    Directory.CreateDirectory(mediaFolder);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    unreadable.Add((Path.GetRelativePath(common, file), T("Schedule.MediaFolderFailed", ex.Message)));
                    continue;
                }

                foreach ((string entry, string target) in toCopy)
                {
                    try
                    {
                        LegacyScheduleReader.ExtractEntry(file, entry, target);
                        copied++;
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                    {
                        issues.Add(new ScheduleIssue(name, Path.GetFileName(entry), T("Item.ImageCopyFailed", ex.Message)));
                    }
                }

                // An earlier import of the same file is replaced; services made by hand are never touched.
                string key = SettingKey(file);
                long id = long.TryParse(await db!.Settings.GetAsync(key, cancellationToken).ConfigureAwait(false), NumberStyles.Integer, CultureInfo.InvariantCulture, out long known) && serviceIds.Contains(known) ? known : 0;
                created = id == 0;
                id = await db.Services.SaveAsync(new Service { Id = id, Name = name, Date = date, Items = items }, cancellationToken).ConfigureAwait(false);
                serviceIds.Add(id);
                await db.Settings.SetAsync(key, id.ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
            }

            services.Add(new ImportedService(name, date, items.Count, created && !dryRun));
        }

        return new ScheduleImportResult
        {
            Files = files.Count,
            Services = services,
            Unreadable = unreadable,
            OldFormat = old.Count,
            Issues = issues,
            ItemCounts = counts,
            ItemsSkipped = skipped,
            ImagesCopied = copied,
            MediaDirectory = mediaDirectory,
        };
    }

    /// <summary>
    /// The service name and date of a schedule file. The date comes from a yyyy-MM-dd in the file name or a parent folder name,
    /// otherwise from the file's last write time. A name that is only a date gets the nearest named parent folder in front.
    /// </summary>
    public static (string Name, DateOnly Date) NameAndDate(string file, string root, string language = UiLanguages.Default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        string stem = Path.GetFileNameWithoutExtension(file).Trim();
        var parents = new List<string>();
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        for (DirectoryInfo? d = Directory.GetParent(Path.GetFullPath(file)); d is not null; d = d.Parent)
        {
            if (d.FullName.Length < full.Length || !d.FullName.StartsWith(full, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            parents.Add(d.Name);
        }

        DateOnly? date = FindDate(stem);
        foreach (string p in parents)
        {
            date ??= FindDate(p);
        }

        date ??= DateOnly.FromDateTime(File.Exists(file) ? File.GetLastWriteTime(file) : DateTime.Today);
        string name = stem;
        if (!stem.Any(char.IsLetter))
        {
            string? named = parents.FirstOrDefault(p => p.Any(char.IsLetter) && FindDate(p) is null);
            if (named is not null)
            {
                name = named + " " + stem;
            }
        }

        return (name.Length == 0 ? ImportText.Get("Schedule.ImportedService", language) : name, date.Value);
    }

    private static DateOnly? FindDate(string text)
    {
        foreach (Match m in DateRegex().Matches(text))
        {
            if (DateOnly.TryParseExact(m.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d))
            {
                return d;
            }
        }

        return null;
    }

    private static async Task<long> BackgroundThemeAsync(LibraryDatabase db, string background, string title, Dictionary<string, long> known, CancellationToken cancellationToken)
    {
        if (known.TryGetValue(background, out long id))
        {
            return id;
        }

        // These themes are for text slides, so they look like the default theme for presentations.
        IReadOnlyDictionary<ThemeKind, long> defaults = await db.Themes.GetKindDefaultsAsync(cancellationToken).ConfigureAwait(false);
        Theme baseTheme = (defaults.TryGetValue(ThemeKind.Presentation, out long presentation) ? await db.Themes.GetAsync(presentation, cancellationToken).ConfigureAwait(false) : null)
            ?? await db.Themes.GetDefaultAsync(cancellationToken).ConfigureAwait(false);
        id = await db.Themes.SaveAsync(baseTheme with { Id = 0, Name = BackgroundThemePrefix + Truncate(title), BackgroundImagePath = background }, cancellationToken).ConfigureAwait(false);
        known[background] = id;
        return id;
    }

    private static TextSlidesItem? TextSlides(string title, LegacyScheduleItem item)
    {
        string[] slides = item.Slides.Where(s => s.Texts.Count > 0).Select(s => string.Join("\n", s.Texts)).ToArray();
        return slides.Length == 0 ? null : new TextSlidesItem(title, slides);
    }

    private static void Count(Dictionary<string, int> counts, string kind) => counts[kind] = counts.GetValueOrDefault(kind) + 1;

    private static string CommonRoot(string source) =>
        File.Exists(source) ? Path.GetDirectoryName(Path.GetFullPath(source))! : Path.GetFullPath(source);

    /// <summary>The setting that remembers which service an imported schedule file became.</summary>
    public static string SettingKey(string file) => "legacy_import.schedule." + ShortHash(NormalisedPath(file), 16);

    /// <summary>A stable folder name per schedule: the (shortened) file name plus a short hash of its full path.</summary>
    private static string MediaFolderName(string file)
    {
        string stem = SafeFileName(Path.GetFileNameWithoutExtension(file));
        return (stem.Length > 40 ? stem[..40].TrimEnd(' ', '.') : stem) + "-" + ShortHash(NormalisedPath(file));
    }

    private static string NormalisedPath(string file) => Path.GetFullPath(file).Replace('\\', '/').ToUpperInvariant();

    private static string ShortHash(string text, int length = 8) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..length];

    private static string SafeFileName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char ch in name)
        {
            sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), ch) >= 0 || ch is '\\' or '/' or ':' ? '_' : ch);
        }

        string s = sb.ToString().Trim().TrimEnd('.');
        return s.Length == 0 ? "item" : s;
    }

    private static string Truncate(string s) => s.Length <= 80 ? s : s[..77] + "...";

    [GeneratedRegex(@"(?<!\d)\d{4}-\d{2}-\d{2}(?!\d)")]
    private static partial Regex DateRegex();
}
