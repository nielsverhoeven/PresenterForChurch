// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using Microsoft.Data.Sqlite;

namespace Pfc.Import.Tests;

internal sealed record FixtureSong(long RowId, string? Title, string[] Paragraphs, string? Author = null, string? Copyright = null, string? Administrator = null,
    string? Reference = null, long Vendor = 0, string? RawRtf = null);

internal static class Rtf
{
    /// <summary>Builds RTF from paragraphs: ASCII as is, Latin-1 letters as \'hh, everything else as \uN? (code page 1252).</summary>
    public static string Make(params string[] paragraphs)
    {
        var sb = new StringBuilder(@"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0\fnil\fcharset0 Arial;}}{\colortbl ;\red0\green0\blue0;}{\*\generator Test Writer 1.0;}\viewkind4\uc1\pard\f0\fs24 ");
        for (int i = 0; i < paragraphs.Length; i++)
        {
            sb.Append(Escape(paragraphs[i]));
            if (i < paragraphs.Length - 1)
            {
                sb.Append("\\par\r\n");
            }
        }

        sb.Append("\\par\r\n}");
        return sb.ToString();
    }

    public static string Escape(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s)
        {
            if (c is '\\' or '{' or '}')
            {
                sb.Append('\\').Append(c);
            }
            else if (c == '\n')
            {
                sb.Append("\\line ");
            }
            else if (c < 128)
            {
                sb.Append(c);
            }
            else if (c <= 255)
            {
                sb.Append("\\'").Append(((int)c).ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
            }
            else
            {
                sb.Append("\\u").Append(((short)c).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('?');
            }
        }

        return sb.ToString();
    }
}

internal static class LegacyFixture
{
    /// <summary>The item uid the fixture gives a song row (links schedule items to songs).</summary>
    public static string ItemUid(long rowId) => "{ITEM-" + rowId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";

    /// <summary>Creates Songs.db and SongWords.db with the custom collation, like the legacy system does.</summary>
    public static string Create(string root, IEnumerable<FixtureSong> songs, bool withAdministratorColumn = true, bool withVendorColumn = true)
    {
        Directory.CreateDirectory(root);
        string songsDb = Path.Combine(root, "Songs.db");
        string wordsDb = Path.Combine(root, "SongWords.db");
        using (SqliteConnection c = Open(songsDb))
        {
            Exec(c, "CREATE TABLE song(title TEXT COLLATE UTF8_U_CI, author TEXT COLLATE UTF8_U_CI, copyright TEXT COLLATE UTF8_U_CI" +
                    (withAdministratorColumn ? ", administrator TEXT" : string.Empty) +
                    ", description TEXT, tags TEXT, reference_number TEXT" + (withVendorColumn ? ", vendor_id INTEGER" : string.Empty) + ", song_item_uid TEXT UNIQUE)");
            Exec(c, "CREATE INDEX ix_song_title ON song(title COLLATE UTF8_U_CI)");
            foreach (FixtureSong s in songs)
            {
                using SqliteCommand cmd = c.CreateCommand();
                cmd.CommandText = "INSERT INTO song(rowid, title, author, copyright, " + (withAdministratorColumn ? "administrator, " : string.Empty) + "description, tags, reference_number" +
                                  (withVendorColumn ? ", vendor_id" : string.Empty) + ", song_item_uid) VALUES($r, $t, $a, $c, " + (withAdministratorColumn ? "$adm, " : string.Empty) + "'desc', 'tag', $ref" + (withVendorColumn ? ", $v" : string.Empty) + ", $uid)";
                cmd.Parameters.AddWithValue("$uid", ItemUid(s.RowId));
                cmd.Parameters.AddWithValue("$r", s.RowId);
                cmd.Parameters.AddWithValue("$t", (object?)s.Title ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$a", (object?)s.Author ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$c", (object?)s.Copyright ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$adm", (object?)s.Administrator ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$ref", (object?)s.Reference ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$v", s.Vendor);
                cmd.ExecuteNonQuery();
            }
        }

        using (SqliteConnection c = Open(wordsDb))
        {
            Exec(c, "CREATE TABLE word(song_id INTEGER, words TEXT COLLATE UTF8_U_CI)");
            Exec(c, "CREATE INDEX ix_word_song ON word(song_id)");
            foreach (FixtureSong s in songs)
            {
                if (s.Paragraphs.Length == 0 && s.RawRtf is null)
                {
                    continue;
                }

                using SqliteCommand cmd = c.CreateCommand();
                cmd.CommandText = "INSERT INTO word(song_id, words) VALUES($s, $w)";
                cmd.Parameters.AddWithValue("$s", s.RowId);
                cmd.Parameters.AddWithValue("$w", s.RawRtf ?? Rtf.Make(s.Paragraphs));
                cmd.ExecuteNonQuery();
            }
        }

        SqliteConnection.ClearAllPools();
        return root;
    }

    public static void AddWordsRow(string root, long songId, string rtf)
    {
        using SqliteConnection c = Open(Path.Combine(root, "SongWords.db"));
        using SqliteCommand cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO word(song_id, words) VALUES($s, $w)";
        cmd.Parameters.AddWithValue("$s", songId);
        cmd.Parameters.AddWithValue("$w", rtf);
        cmd.ExecuteNonQuery();
        SqliteConnection.ClearAllPools();
    }

    private static SqliteConnection Open(string path)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        c.Open();
        c.CreateCollation("UTF8_U_CI", (a, b) => string.Compare(a, b, StringComparison.OrdinalIgnoreCase));
        return c;
    }

    private static void Exec(SqliteConnection c, string sql)
    {
        using SqliteCommand cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}

internal sealed class TempDir : IDisposable
{
    public TempDir() => Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pfc-import-" + Guid.NewGuid().ToString("N"));

    public string Path { get; }

    public string Sub(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Path, true);
        }
        catch (IOException)
        {
        }
    }
}
