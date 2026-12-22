// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Pfc.Domain;

namespace Pfc.Import;

/// <summary>One song record as stored by the legacy system.</summary>
public sealed record LegacySong(
    long RowId,
    string? Title,
    string? Author,
    string? Copyright,
    string? Administrator,
    string? ReferenceNumber,
    string? VendorId,
    IReadOnlyList<string> WordsRtf,
    string? ItemUid = null);

/// <summary>The contents of the legacy song library.</summary>
/// <param name="Songs">The song records.</param>
/// <param name="Notes">Notes about the source (missing columns, which folder was used, ...).</param>
/// <param name="DataFolder">The folder the databases were read from.</param>
public sealed record LegacyLibrary(IReadOnlyList<LegacySong> Songs, IReadOnlyList<string> Notes, string DataFolder = "");

/// <summary>Reads the legacy song databases read-only. Never modifies the source.</summary>
public static class LegacyReader
{
    /// <summary>Name of the custom collation the legacy databases use.</summary>
    public const string CollationName = "UTF8_U_CI";

    /// <summary>
    /// Locates <c>Songs.db</c> and <c>SongWords.db</c>. The folder may be the data folder itself, a folder with a <c>Data</c>
    /// subfolder, or any folder above the legacy profile layout (<c>Profiles/&lt;profile&gt;/v6.1/Databases/Data</c>); then the
    /// most recently written song database outside backup ("Archive") folders is used.
    /// </summary>
    public static (string Songs, string Words) FindFiles(string folder) => FindFiles(folder, out _);

    /// <summary>Same as <see cref="FindFiles(string)"/>, and lists other candidate data folders that were not used.</summary>
    public static (string Songs, string Words) FindFiles(string folder, out IReadOnlyList<string> otherCandidates) =>
        FindFiles(folder, out otherCandidates, UiLanguages.Default);

    private static (string Songs, string Words) FindFiles(string folder, out IReadOnlyList<string> otherCandidates, string language)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        otherCandidates = [];
        foreach (string dir in new[] { folder, Path.Combine(folder, "Data") })
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            string? songs = Find(dir, "Songs.db");
            string? words = Find(dir, "SongWords.db");
            if (songs is not null)
            {
                return (songs, words ?? string.Empty);
            }
        }

        if (Directory.Exists(folder))
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive, MaxRecursionDepth = 8 };
            List<string> found = Directory.EnumerateFiles(folder, "Songs.db", options)
                .Where(f => !IsBackupPath(Path.GetRelativePath(folder, f)))
                .OrderByDescending(f => File.GetLastWriteTimeUtc(f))
                .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (found.Count > 0)
            {
                string dir = Path.GetDirectoryName(found[0])!;
                otherCandidates = found.Skip(1).Select(f => Path.GetDirectoryName(f)!).ToList();
                return (found[0], Find(dir, "SongWords.db") ?? string.Empty);
            }
        }

        throw new FileNotFoundException(ImportText.Get("Error.SongsDbNotFound", language));
    }

    internal static bool IsBackupPath(string relative) =>
        relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(p => p.Equals("Archive", StringComparison.OrdinalIgnoreCase) || p.Equals("Backup", StringComparison.OrdinalIgnoreCase) || p.Equals("Backups", StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads all songs and their lyrics (RTF). Notes and errors are written in <paramref name="language"/>.</summary>
    public static LegacyLibrary Read(string folder, string language = UiLanguages.Default)
    {
        (string songsPath, string wordsPath) = FindFiles(folder, out IReadOnlyList<string> others, language);
        var notes = new List<string>();
        string dataFolder = Path.GetDirectoryName(Path.GetFullPath(songsPath)) ?? folder;
        if (others.Count > 0)
        {
            notes.Add(ImportText.Format("Source.OtherFolders", language, others.Count, Path.GetRelativePath(Path.GetFullPath(folder), dataFolder)));
        }
        var songs = new List<LegacySong>();
        Dictionary<long, List<string>> words = [];

        if (wordsPath.Length == 0)
        {
            notes.Add(ImportText.Get("Source.NoWordsDb", language));
        }
        else
        {
            using SqliteConnection wc = OpenReadOnly(wordsPath);
            HashSet<string> cols = Columns(wc, "word");
            if (!cols.Contains("song_id") || !cols.Contains("words"))
            {
                notes.Add(ImportText.Get("Source.NoWordTable", language));
            }
            else
            {
                using SqliteCommand cmd = wc.CreateCommand();
                cmd.CommandText = "SELECT song_id, words FROM word ORDER BY song_id, rowid";
                using SqliteDataReader r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (r.IsDBNull(0))
                    {
                        continue;
                    }

                    long id = Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture);
                    string? w = Text(r, 1);
                    if (string.IsNullOrWhiteSpace(w))
                    {
                        continue;
                    }

                    if (!words.TryGetValue(id, out List<string>? list))
                    {
                        words[id] = list = [];
                    }

                    list.Add(w);
                }
            }
        }

        using SqliteConnection sc = OpenReadOnly(songsPath);
        HashSet<string> songCols = Columns(sc, "song");
        if (songCols.Count == 0)
        {
            throw new InvalidDataException(ImportText.Get("Error.NoSongTable", language));
        }

        string[] wanted = ["title", "author", "copyright", "administrator", "reference_number", "vendor_id", "song_item_uid"];
        string[] present = wanted.Where(songCols.Contains).ToArray();
        foreach (string missing in wanted.Where(c => !songCols.Contains(c) && c != "song_item_uid"))
        {
            notes.Add(ImportText.Format("Source.MissingColumn", language, missing));
        }

        using (SqliteCommand cmd = sc.CreateCommand())
        {
            cmd.CommandText = "SELECT rowid" + string.Concat(present.Select(c => ", \"" + c + "\"")) + " FROM song ORDER BY rowid";
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                long rowId = r.GetInt64(0);
                string? Get(string col)
                {
                    int idx = Array.IndexOf(present, col);
                    return idx < 0 ? null : Text(r, idx + 1);
                }

                songs.Add(new LegacySong(rowId, Get("title"), Get("author"), Get("copyright"), Get("administrator"),
                    Get("reference_number"), Get("vendor_id"), words.TryGetValue(rowId, out List<string>? w) ? w : [], Get("song_item_uid")));
            }
        }

        return new LegacyLibrary(songs, notes, dataFolder);
    }

    internal static SqliteConnection OpenReadOnly(string path)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
        var c = new SqliteConnection(cs);
        c.Open();
        c.CreateCollation(CollationName, (a, b) => string.Compare(a, b, StringComparison.OrdinalIgnoreCase));
        return c;
    }

    internal static HashSet<string> Columns(SqliteConnection c, string table)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using SqliteCommand cmd = c.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({table})";
        using SqliteDataReader r = cmd.ExecuteReader();
        while (r.Read())
        {
            set.Add(r.GetString(1));
        }

        return set;
    }

    internal static string? Text(SqliteDataReader r, int ordinal)
    {
        if (r.IsDBNull(ordinal))
        {
            return null;
        }

        object v = r.GetValue(ordinal);
        if (v is byte[] bytes)
        {
            try
            {
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.Latin1.GetString(bytes);
            }
        }

        return Convert.ToString(v, CultureInfo.InvariantCulture);
    }

    private static string? Find(string dir, string name) =>
        Directory.GetFiles(dir).FirstOrDefault(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase));
}
