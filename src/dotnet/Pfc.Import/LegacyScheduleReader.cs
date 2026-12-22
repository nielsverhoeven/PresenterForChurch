// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Pfc.Domain;

namespace Pfc.Import;

/// <summary>Kind of an item in a legacy schedule.</summary>
public enum LegacyItemKind
{
    /// <summary>A song (linked to the song library by its item uid).</summary>
    Song,

    /// <summary>A Bible reading; the title holds the reference and the translation.</summary>
    Scripture,

    /// <summary>Custom slides (text and images).</summary>
    Presentation,

    /// <summary>A still image.</summary>
    Image,

    /// <summary>A video clip.</summary>
    Video,

    /// <summary>A slide-show document of an office package.</summary>
    SlideShow,

    /// <summary>Anything else (live feeds, web pages, unknown kinds).</summary>
    Other,
}

/// <summary>One slide of a legacy schedule item.</summary>
/// <param name="Texts">Visible text boxes as plain text, in layer order.</param>
/// <param name="Images">Images on the slide, largest first: the archive entry name and the share of the slide it covers (0..1).</param>
/// <param name="MissingImages">Pictures the slide refers to that are missing in the archive.</param>
public sealed record LegacySlide(IReadOnlyList<string> Texts, IReadOnlyList<LegacySlideImage> Images, int MissingImages = 0);

/// <summary>An image on a legacy slide.</summary>
/// <param name="Entry">Name of the file inside the schedule archive.</param>
/// <param name="Coverage">Share of the slide the image covers, 0..1.</param>
public sealed record LegacySlideImage(string Entry, double Coverage);

/// <summary>One item of a legacy schedule.</summary>
/// <param name="Type">The raw item type of the legacy system.</param>
/// <param name="Kind">The kind of item.</param>
/// <param name="Title">The title as shown in the schedule.</param>
/// <param name="ItemUid">Uid that links a song to the song library.</param>
/// <param name="Slides">The slides, in order.</param>
public sealed record LegacyScheduleItem(int Type, LegacyItemKind Kind, string Title, string? ItemUid, IReadOnlyList<LegacySlide> Slides);

/// <summary>A legacy schedule file.</summary>
/// <param name="FilePath">Full path of the schedule file.</param>
/// <param name="Items">The items, in schedule order.</param>
public sealed record LegacySchedule(string FilePath, IReadOnlyList<LegacyScheduleItem> Items);

/// <summary>
/// Reads legacy schedule files (<c>.ewsx</c>): a zip archive with a SQLite database <c>main.db</c> that holds the items as
/// presentations with slides, elements and resources, and a <c>media</c> folder with the images. Read-only.
/// </summary>
public static partial class LegacyScheduleReader
{
    /// <summary>File extension of schedules in the current legacy format.</summary>
    public const string Extension = ".ewsx";

    /// <summary>File extension of schedules in the old legacy format, which is not supported.</summary>
    public const string OldExtension = ".ews";

    // Element types and resource types of the legacy layout database.
    private const int ElementImage = 2;
    private const int ElementText = 6;
    private const int ResourceImage = 2;
    private const int ResourceText = 6;

    // Text element style that holds the lyrics on song slides (the others are footers and hidden placeholders).
    private const int SongLyricsStyle = 4;

    /// <summary>Maps the legacy item type to a kind.</summary>
    public static LegacyItemKind KindOf(int type) => type switch
    {
        1 => LegacyItemKind.Video,
        2 => LegacyItemKind.Image,
        6 => LegacyItemKind.Song,
        7 => LegacyItemKind.Scripture,
        8 => LegacyItemKind.Presentation,
        10 => LegacyItemKind.SlideShow,
        _ => LegacyItemKind.Other,
    };

    /// <summary>Finds schedule files: the file itself, or all schedules below a folder (sorted by path).</summary>
    public static (IReadOnlyList<string> Current, IReadOnlyList<string> Old) FindFiles(string fileOrFolder, string language = UiLanguages.Default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileOrFolder);
        if (File.Exists(fileOrFolder))
        {
            return fileOrFolder.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? ([fileOrFolder], []) : ([], [fileOrFolder]);
        }

        if (!Directory.Exists(fileOrFolder))
        {
            throw new DirectoryNotFoundException(ImportText.Get("Error.ScheduleFolderNotFound", language));
        }

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
        // Backup folders hold copies of schedules that would otherwise become duplicate services.
        string[] Search(string extension) => Directory.EnumerateFiles(fileOrFolder, "*" + extension, options)
            .Where(f => f.EndsWith(extension, StringComparison.OrdinalIgnoreCase) && !LegacyReader.IsBackupPath(Path.GetRelativePath(fileOrFolder, f)))
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        string[] current = Search(Extension);
        string[] old = Search(OldExtension);
        return (current, old);
    }

    /// <summary>Reads one schedule file.</summary>
    /// <exception cref="InvalidDataException">The file is not a readable schedule.</exception>
    public static LegacySchedule Read(string path, string language = UiLanguages.Default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string temp = Path.Combine(Path.GetTempPath(), "pfc-legacy-" + Guid.NewGuid().ToString("N") + ".db");
        bool noMainDb = false;
        try
        {
            HashSet<string> entries;
            using (ZipArchive zip = ZipFile.OpenRead(path))
            {
                ZipArchiveEntry? main = zip.Entries.FirstOrDefault(e => NormaliseEntry(e.FullName).Equals("main.db", StringComparison.OrdinalIgnoreCase));
                if (main is null)
                {
                    noMainDb = true;
                    throw new InvalidDataException(ImportText.Get("Schedule.NoMainDb", language));
                }

                main.ExtractToFile(temp);
                entries = zip.Entries.Select(e => NormaliseEntry(e.FullName)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            }

            using SqliteConnection c = LegacyReader.OpenReadOnly(temp);
            return new LegacySchedule(path, ReadItems(c, entries));
        }
        catch (InvalidDataException ex) when (!noMainDb)
        {
            // The message of the zip reader is English; other languages get an explanation around it.
            throw new InvalidDataException(ImportText.Format("Schedule.NotReadable", language, ex.Message), ex);
        }
        catch (Exception ex) when (ex is SqliteException or FormatException or OverflowException or InvalidCastException)
        {
            throw new InvalidDataException(ImportText.Format("Schedule.DatabaseUnreadable", language, ex.Message), ex);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                TryDelete(temp + suffix);
            }
        }
    }

    /// <summary>Normalises a zip entry name to forward slashes (the legacy system writes backslashes).</summary>
    public static string NormaliseEntry(string name) => name.Replace('\\', '/').TrimStart('/');

    /// <summary>Copies one archive entry to a file.</summary>
    public static void ExtractEntry(string schedulePath, string entry, string destination)
    {
        using ZipArchive zip = ZipFile.OpenRead(schedulePath);
        ZipArchiveEntry e = zip.Entries.FirstOrDefault(x => NormaliseEntry(x.FullName).Equals(entry, StringComparison.OrdinalIgnoreCase))
                            ?? throw new FileNotFoundException("The image is missing in the schedule archive.", entry);
        e.ExtractToFile(destination, overwrite: true);
    }

    /// <summary>Splits a reading title such as "Johannes 3:16-18 (ABC)" into the reference text and the translation.</summary>
    public static (string Reference, string? Translation) SplitScriptureTitle(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        Match m = TranslationSuffix().Match(title);
        return m.Success ? (m.Groups["ref"].Value.Trim(), m.Groups["tr"].Value.Trim()) : (title.Trim(), null);
    }

    private static List<LegacyScheduleItem> ReadItems(SqliteConnection c, HashSet<string> entries)
    {
        if (LegacyReader.Columns(c, "presentation").Count == 0 || LegacyReader.Columns(c, "slide").Count == 0)
        {
            throw new InvalidDataException("The schedule database has no presentation or slide table.");
        }

        bool hasGroupLevel = LegacyReader.Columns(c, "presentation").Contains("group_level");
        var items = new List<(long Id, int Type, string Title, string? Uid)>();
        using (SqliteCommand cmd = c.CreateCommand())
        {
            // Items of the schedule itself have group level 0; higher levels hold the themes and defaults the items refer to.
            cmd.CommandText = "SELECT rowid, presentation_type, title, presentation_uid FROM presentation" +
                              (hasGroupLevel ? " WHERE coalesce(group_level, 0) = 0" : string.Empty) + " ORDER BY order_index, rowid";
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                items.Add((r.GetInt64(0), int.TryParse(LegacyReader.Text(r, 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int type) ? type : -1,
                    (LegacyReader.Text(r, 2) ?? string.Empty).Trim(), LegacyReader.Text(r, 3)));
            }
        }

        var result = new List<LegacyScheduleItem>(items.Count);
        foreach ((long id, int type, string title, string? uid) in items)
        {
            LegacyItemKind kind = KindOf(type);
            result.Add(new LegacyScheduleItem(type, kind, title, uid, ReadSlides(c, id, kind, entries)));
        }

        return result;
    }

    private static List<LegacySlide> ReadSlides(SqliteConnection c, long presentationId, LegacyItemKind kind, HashSet<string> entries)
    {
        var slides = new List<LegacySlide>();
        var slideIds = new List<long>();
        using (SqliteCommand cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT rowid FROM slide WHERE presentation_id = $p ORDER BY order_index, rowid";
            cmd.Parameters.AddWithValue("$p", presentationId);
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                slideIds.Add(r.GetInt64(0));
            }
        }

        foreach (long slideId in slideIds)
        {
            var texts = new List<string>();
            var images = new List<LegacySlideImage>();
            int missing = 0;
            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = """
                SELECT e.element_type, e.element_style_type, e.width, e.height,
                       (SELECT p.value FROM element_property_group g JOIN element_property p ON p.group_id = g.rowid
                         WHERE g.link_id = e.rowid AND g.group_name = 'Element' AND p."key" = 'Hidden' LIMIT 1) AS hidden,
                       res.resource_type,
                       (SELECT t.rtf FROM resource_text t WHERE t.resource_id = res.rowid LIMIT 1) AS rtf,
                       (SELECT f.filename FROM resource_image i LEFT JOIN file f ON f.rowid = i.file_id WHERE i.resource_id = res.rowid LIMIT 1) AS image
                FROM element e LEFT JOIN resource res ON res.rowid = e.foreground_resource_id
                WHERE e.slide_id = $s
                ORDER BY e.order_index, e.rowid
                """;
            cmd.Parameters.AddWithValue("$s", slideId);
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                int elementType = Int(r, 0);
                int style = Int(r, 1);
                bool hidden = LegacyReader.Text(r, 4) is "1" or "true" or "True";
                int resourceType = Int(r, 5);
                if (hidden)
                {
                    continue;
                }

                if (elementType == ElementText && resourceType == ResourceText)
                {
                    if (kind == LegacyItemKind.Song && style != SongLyricsStyle)
                    {
                        continue;
                    }

                    string text = RtfReader.ToPlainText(LegacyReader.Text(r, 6));
                    if (text.Length > 0)
                    {
                        texts.Add(text);
                    }
                }
                else if (elementType == ElementImage && resourceType == ResourceImage && LegacyReader.Text(r, 7) is { Length: > 0 } file)
                {
                    string entry = NormaliseEntry("media/" + file);
                    if (entries.Contains(entry))
                    {
                        images.Add(new LegacySlideImage(entry, Size(r, 2) * Size(r, 3)));
                    }
                    else
                    {
                        missing++;
                    }
                }
            }

            slides.Add(new LegacySlide(texts, images.OrderByDescending(i => i.Coverage).ToList(), missing));
        }

        return slides;
    }

    private static int Int(SqliteDataReader r, int ordinal) =>
        int.TryParse(LegacyReader.Text(r, ordinal), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : -1;

    private static double Size(SqliteDataReader r, int ordinal) =>
        double.TryParse(LegacyReader.Text(r, ordinal), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && !double.IsNaN(v) ? Math.Clamp(v, 0, 1) : 1;

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [GeneratedRegex(@"^(?<ref>.*?)\s*\((?<tr>[^()]+)\)\s*$")]
    private static partial Regex TranslationSuffix();
}
