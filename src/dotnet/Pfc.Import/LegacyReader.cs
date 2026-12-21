// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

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
    IReadOnlyList<string> WordsRtf);

/// <summary>The contents of the legacy song library.</summary>
public sealed record LegacyLibrary(IReadOnlyList<LegacySong> Songs, IReadOnlyList<string> Notes);

/// <summary>Reads the legacy song databases read-only. Never modifies the source.</summary>
public static class LegacyReader
{
    /// <summary>Name of the custom collation the legacy databases use.</summary>
    public const string CollationName = "UTF8_U_CI";

    /// <summary>Locates <c>Songs.db</c> and <c>SongWords.db</c> in the folder (or in a <c>Data</c> subfolder).</summary>
    public static (string Songs, string Words) FindFiles(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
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

        throw new FileNotFoundException("Songs.db was not found in the legacy data folder.");
    }

    /// <summary>Reads all songs and their lyrics (RTF).</summary>
    public static LegacyLibrary Read(string folder)
    {
        (string songsPath, string wordsPath) = FindFiles(folder);
        var notes = new List<string>();
        var songs = new List<LegacySong>();
        Dictionary<long, List<string>> words = [];

        if (wordsPath.Length == 0)
        {
            notes.Add("SongWords.db was not found: no lyrics could be read.");
        }
        else
        {
            using SqliteConnection wc = OpenReadOnly(wordsPath);
            HashSet<string> cols = Columns(wc, "word");
            if (!cols.Contains("song_id") || !cols.Contains("words"))
            {
                notes.Add("Table 'word' (columns song_id, words) is missing in SongWords.db: no lyrics could be read.");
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
            throw new InvalidDataException("Table 'song' was not found in Songs.db.");
        }

        string[] wanted = ["title", "author", "copyright", "administrator", "reference_number", "vendor_id"];
        string[] present = wanted.Where(songCols.Contains).ToArray();
        foreach (string missing in wanted.Where(c => !songCols.Contains(c)))
        {
            notes.Add($"Column 'song.{missing}' is missing in Songs.db; it was treated as empty.");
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
                    Get("reference_number"), Get("vendor_id"), words.TryGetValue(rowId, out List<string>? w) ? w : []));
            }
        }

        return new LegacyLibrary(songs, notes);
    }

    private static SqliteConnection OpenReadOnly(string path)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
        var c = new SqliteConnection(cs);
        c.Open();
        c.CreateCollation(CollationName, (a, b) => string.Compare(a, b, StringComparison.OrdinalIgnoreCase));
        return c;
    }

    private static HashSet<string> Columns(SqliteConnection c, string table)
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

    private static string? Text(SqliteDataReader r, int ordinal)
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
