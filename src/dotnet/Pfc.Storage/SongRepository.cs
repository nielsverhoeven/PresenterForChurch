// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Pfc.Domain;

namespace Pfc.Storage;

/// <summary>A row of the song list or of search results.</summary>
public sealed record SongSummary(long Id, string Title, string? Songbook, int? SongbookNumber, string? FirstLine, bool ExactNumberMatch = false);

/// <summary>A songbook of the library with the number of its songs.</summary>
public sealed record SongbookSummary(string Name, int Count);

/// <summary>Result of a batch save.</summary>
public sealed record SongSaveResult(long Id, bool Created);

/// <summary>Songs with full-text search (FTS5, diacritic folding, prefix matching, songbook numbers).</summary>
public sealed partial class SongRepository
{
    private readonly LibraryDatabase _db;

    internal SongRepository(LibraryDatabase db) => _db = db;

    /// <summary>Inserts or updates a song. A song without id but with a <see cref="Song.SourceKey"/> that already exists updates that song.</summary>
    /// <returns>The song id.</returns>
    public async Task<long> SaveAsync(Song song, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(song);
        SongSaveResult[] r = await SaveManyAsync([song], cancellationToken).ConfigureAwait(false);
        return r[0].Id;
    }

    /// <summary>Saves many songs in one transaction (used by the import).</summary>
    public Task<SongSaveResult[]> SaveManyAsync(IEnumerable<Song> songs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(songs);
        Song[] list = songs.ToArray();
        long now = _db.Now.ToUnixTimeMilliseconds();
        return _db.RunAsync(c =>
        {
            using SqliteTransaction tx = c.BeginTransaction();
            var results = new SongSaveResult[list.Length];
            for (int i = 0; i < list.Length; i++)
            {
                results[i] = Upsert(c, tx, list[i], now);
            }

            tx.Commit();
            return results;
        }, cancellationToken);
    }

    /// <summary>Loads a song, or null.</summary>
    public Task<Song?> GetAsync(long id, CancellationToken cancellationToken = default) =>
        _db.RunAsync(c => ReadSongs(c, "WHERE id = $id", p => p.AddWithValue("$id", id)).FirstOrDefault(), cancellationToken);

    /// <summary>Loads several songs (missing ids are skipped).</summary>
    public Task<IReadOnlyList<Song>> GetManyAsync(IEnumerable<long> ids, CancellationToken cancellationToken = default)
    {
        long[] idList = ids.Distinct().ToArray();
        return _db.RunAsync<IReadOnlyList<Song>>(c =>
        {
            var result = new List<Song>(idList.Length);
            foreach (long[] chunk in idList.Chunk(500))
            {
                string inList = string.Join(",", chunk.Select(i => i.ToString(CultureInfo.InvariantCulture)));
                result.AddRange(ReadSongs(c, $"WHERE id IN ({inList})", null));
            }

            return result;
        }, cancellationToken);
    }

    /// <summary>All songs, ordered by title (used by exports; use <see cref="ListAsync"/> for the UI).</summary>
    public Task<IReadOnlyList<Song>> GetAllAsync(CancellationToken cancellationToken = default) =>
        _db.RunAsync<IReadOnlyList<Song>>(c => ReadSongs(c, "ORDER BY title COLLATE NOCASE", null).ToList(), cancellationToken);

    /// <summary>Lists songs (without lyrics) ordered by title.</summary>
    public Task<IReadOnlyList<SongSummary>> ListAsync(int skip = 0, int take = int.MaxValue, CancellationToken cancellationToken = default) =>
        _db.RunAsync<IReadOnlyList<SongSummary>>(c =>
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = "SELECT id, title, songbook, songbook_number FROM song ORDER BY title COLLATE NOCASE LIMIT $take OFFSET $skip";
            cmd.Parameters.AddWithValue("$take", take);
            cmd.Parameters.AddWithValue("$skip", skip);
            var list = new List<SongSummary>();
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new SongSummary(r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetInt32(3), null));
            }

            return list;
        }, cancellationToken);

    /// <summary>Lists the songs of one songbook (without lyrics) ordered by number, then by title.</summary>
    public Task<IReadOnlyList<SongSummary>> ListBySongbookAsync(string songbook, int skip = 0, int take = int.MaxValue, CancellationToken cancellationToken = default) =>
        _db.RunAsync<IReadOnlyList<SongSummary>>(c =>
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = "SELECT id, title, songbook, songbook_number FROM song WHERE songbook_key = $b " +
                              "ORDER BY songbook_number IS NULL, songbook_number, title COLLATE NOCASE LIMIT $take OFFSET $skip";
            cmd.Parameters.AddWithValue("$b", TextFolding.Fold(songbook));
            cmd.Parameters.AddWithValue("$take", take);
            cmd.Parameters.AddWithValue("$skip", skip);
            var list = new List<SongSummary>();
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new SongSummary(r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetInt32(3), null));
            }

            return list;
        }, cancellationToken);

    /// <summary>The songbooks that have songs, ordered by name. Names that only differ in case or diacritics are one songbook.</summary>
    public Task<IReadOnlyList<SongbookSummary>> ListSongbooksAsync(CancellationToken cancellationToken = default) =>
        _db.RunAsync<IReadOnlyList<SongbookSummary>>(c =>
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = "SELECT MIN(songbook), COUNT(*) FROM song WHERE songbook_key IS NOT NULL AND songbook_key <> '' GROUP BY songbook_key ORDER BY MIN(songbook) COLLATE NOCASE";
            var list = new List<SongbookSummary>();
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new SongbookSummary(r.GetString(0), r.GetInt32(1)));
            }

            return list;
        }, cancellationToken);

    /// <summary>Number of songs.</summary>
    public Task<long> CountAsync(CancellationToken cancellationToken = default) =>
        _db.RunAsync(c => Scalar<long>(c, "SELECT COUNT(*) FROM song"), cancellationToken);

    /// <summary>Deletes a song. Returns false when it did not exist.</summary>
    public Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default) =>
        _db.RunAsync(c =>
        {
            using SqliteTransaction tx = c.BeginTransaction();
            Exec(c, tx, "DELETE FROM song_fts WHERE rowid = $id", ("$id", id));
            int n = Exec(c, tx, "DELETE FROM song WHERE id = $id", ("$id", id));
            tx.Commit();
            return n > 0;
        }, cancellationToken);

    /// <summary>Finds the id of the song imported from the given source key.</summary>
    public Task<long?> FindIdBySourceKeyAsync(string sourceKey, CancellationToken cancellationToken = default) =>
        _db.RunAsync(c =>
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = "SELECT id FROM song WHERE source_key = $k";
            cmd.Parameters.AddWithValue("$k", sourceKey);
            object? v = cmd.ExecuteScalar();
            return v is null ? (long?)null : Convert.ToInt64(v, CultureInfo.InvariantCulture);
        }, cancellationToken);

    /// <summary>Ids of the songs with the given CCLI song number, oldest first.</summary>
    public Task<IReadOnlyList<long>> FindIdsByCcliNumberAsync(string ccliNumber, CancellationToken cancellationToken = default) =>
        _db.RunAsync<IReadOnlyList<long>>(c =>
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = "SELECT id FROM song WHERE ccli_number = $n ORDER BY id";
            cmd.Parameters.AddWithValue("$n", ccliNumber.Trim());
            var ids = new List<long>();
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                ids.Add(r.GetInt64(0));
            }

            return ids;
        }, cancellationToken);

    /// <summary>
    /// Searches title, first line, text and songbook number. Prefix matching, diacritics ignored.
    /// A query like <c>Ps 42</c> or <c>Song 123</c> (songbook abbreviation + number) puts the exact songbook hit first.
    /// </summary>
    public Task<IReadOnlyList<SongSummary>> SearchAsync(string query, int limit = 50, CancellationToken cancellationToken = default) =>
        _db.RunAsync<IReadOnlyList<SongSummary>>(c => Search(c, query, limit, null), cancellationToken);

    /// <summary>Searches like <see cref="SearchAsync"/>, within one songbook when <paramref name="songbook"/> is given.</summary>
    public Task<IReadOnlyList<SongSummary>> SearchInSongbookAsync(string query, string? songbook, int limit = 50, CancellationToken cancellationToken = default) =>
        _db.RunAsync<IReadOnlyList<SongSummary>>(c => Search(c, query, limit, string.IsNullOrEmpty(songbook) ? null : TextFolding.Fold(songbook)), cancellationToken);

    // ------------------------------------------------------------------ internals

    private static List<SongSummary> Search(SqliteConnection c, string? query, int limit, string? songbookKey)
    {
        var results = new List<SongSummary>();
        if (string.IsNullOrWhiteSpace(query) || limit <= 0)
        {
            return results;
        }

        string q = query.Trim();
        var seen = new HashSet<long>();
        Match m = NumberQuery().Match(q);
        if (m.Success && int.TryParse(m.Groups["num"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
        {
            string book = TextFolding.Fold(m.Groups["book"].Value);
            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = "SELECT s.id, s.title, s.songbook, s.songbook_number, f.first_line FROM song s LEFT JOIN song_fts f ON f.rowid = s.id " +
                              "WHERE s.songbook_number = $n" + (book.Length > 0 ? " AND s.songbook_key LIKE $b || '%'" : string.Empty) +
                              (songbookKey is not null ? " AND s.songbook_key = $only" : string.Empty) +
                              " ORDER BY s.songbook_key, s.title LIMIT $limit";
            cmd.Parameters.AddWithValue("$n", number);
            cmd.Parameters.AddWithValue("$limit", limit);
            if (book.Length > 0)
            {
                cmd.Parameters.AddWithValue("$b", book);
            }

            if (songbookKey is not null)
            {
                cmd.Parameters.AddWithValue("$only", songbookKey);
            }

            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                long id = r.GetInt64(0);
                if (seen.Add(id))
                {
                    results.Add(new SongSummary(id, r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetInt32(3), r.IsDBNull(4) ? null : r.GetString(4), true));
                }
            }
        }

        string? match = BuildMatch(q);
        if (match is null || results.Count >= limit)
        {
            return results;
        }

        using (SqliteCommand cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT s.id, s.title, s.songbook, s.songbook_number, f.first_line FROM song_fts f JOIN song s ON s.id = f.rowid " +
                              "WHERE song_fts MATCH $q" + (songbookKey is not null ? " AND s.songbook_key = $only" : string.Empty) +
                              " ORDER BY bm25(song_fts, 10.0, 4.0, 1.0, 6.0) LIMIT $limit";
            cmd.Parameters.AddWithValue("$q", match);
            if (songbookKey is not null)
            {
                cmd.Parameters.AddWithValue("$only", songbookKey);
            }

            cmd.Parameters.AddWithValue("$limit", limit);
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read() && results.Count < limit)
            {
                long id = r.GetInt64(0);
                if (seen.Add(id))
                {
                    results.Add(new SongSummary(id, r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetInt32(3), r.IsDBNull(4) ? null : r.GetString(4)));
                }
            }
        }

        return results;
    }

    private static string? BuildMatch(string q)
    {
        var tokens = TokenRegex().Matches(q).Select(t => t.Value).Take(12).ToArray();
        return tokens.Length == 0 ? null : string.Join(' ', tokens.Select(t => "\"" + t + "\"*"));
    }

    internal static List<Song> ReadSongs(SqliteConnection c, string tail, Action<SqliteParameterCollection>? bind, SqliteTransaction? tx = null)
    {
        using SqliteCommand cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id, title, authors_json, copyright, ccli_number, songbook, songbook_number, language, sections_json, arrangements_json, default_arrangement, source_key FROM song " + tail;
        bind?.Invoke(cmd.Parameters);
        var list = new List<Song>();
        using SqliteDataReader r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new Song
            {
                Id = r.GetInt64(0),
                Title = r.GetString(1),
                Authors = StorageJson.Deserialize<List<string>>(r.GetString(2)),
                Copyright = r.IsDBNull(3) ? null : r.GetString(3),
                CcliNumber = r.IsDBNull(4) ? null : r.GetString(4),
                Songbook = r.IsDBNull(5) ? null : r.GetString(5),
                SongbookNumber = r.IsDBNull(6) ? null : r.GetInt32(6),
                Language = r.IsDBNull(7) ? null : r.GetString(7),
                Sections = StorageJson.Deserialize<List<SongSection>>(r.GetString(8)),
                Arrangements = StorageJson.Deserialize<List<Arrangement>>(r.GetString(9)),
                DefaultArrangement = r.IsDBNull(10) ? null : r.GetString(10),
                SourceKey = r.IsDBNull(11) ? null : r.GetString(11),
            });
        }

        return list;
    }

    internal static SongSaveResult Upsert(SqliteConnection c, SqliteTransaction tx, Song song, long now)
    {
        long id = song.Id;
        if (id == 0 && song.SourceKey is not null)
        {
            using SqliteCommand find = c.CreateCommand();
            find.Transaction = tx;
            find.CommandText = "SELECT id FROM song WHERE source_key = $k";
            find.Parameters.AddWithValue("$k", song.SourceKey);
            object? existing = find.ExecuteScalar();
            if (existing is not null)
            {
                id = Convert.ToInt64(existing, CultureInfo.InvariantCulture);
            }
        }

        bool create = id == 0;
        using SqliteCommand cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = create
            ? "INSERT INTO song(title, authors_json, copyright, ccli_number, songbook, songbook_key, songbook_number, language, sections_json, arrangements_json, default_arrangement, source_key, created_at, updated_at) " +
              "VALUES($title, $authors, $copyright, $ccli, $songbook, $key, $number, $lang, $sections, $arr, $defarr, $source, $now, $now); SELECT last_insert_rowid();"
            : "UPDATE song SET title=$title, authors_json=$authors, copyright=$copyright, ccli_number=$ccli, songbook=$songbook, songbook_key=$key, songbook_number=$number, language=$lang, " +
              "sections_json=$sections, arrangements_json=$arr, default_arrangement=$defarr, source_key=$source, updated_at=$now WHERE id=$id; SELECT $id;";
        cmd.Parameters.AddWithValue("$title", song.Title);
        cmd.Parameters.AddWithValue("$authors", StorageJson.Serialize(song.Authors));
        cmd.Parameters.AddWithValue("$copyright", (object?)song.Copyright ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ccli", (object?)song.CcliNumber ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$songbook", (object?)song.Songbook ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$key", string.IsNullOrEmpty(song.Songbook) ? DBNull.Value : TextFolding.Fold(song.Songbook));
        cmd.Parameters.AddWithValue("$number", (object?)song.SongbookNumber ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$lang", (object?)song.Language ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$sections", StorageJson.Serialize(song.Sections));
        cmd.Parameters.AddWithValue("$arr", StorageJson.Serialize(song.Arrangements));
        cmd.Parameters.AddWithValue("$defarr", (object?)song.DefaultArrangement ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$source", (object?)song.SourceKey ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$now", now);
        if (!create)
        {
            cmd.Parameters.AddWithValue("$id", id);
        }

        long savedId = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (!create && Convert.ToInt32(Scalar<long>(c, tx, $"SELECT changes()"), CultureInfo.InvariantCulture) == 0)
        {
            throw new StorageException($"Song {id} does not exist.");
        }

        WriteSearchRow(c, tx, song with { Id = savedId });
        return new SongSaveResult(savedId, create);
    }

    internal static void WriteSearchRow(SqliteConnection c, SqliteTransaction tx, Song song)
    {
        Exec(c, tx, "DELETE FROM song_fts WHERE rowid = $id", ("$id", song.Id));
        var body = new StringBuilder();
        foreach (SongSection s in song.Sections)
        {
            foreach (string line in s.Lines)
            {
                body.Append(line).Append(' ');
            }
        }

        string number = song.SongbookNumber is { } n ? $"{song.Songbook} {n.ToString(CultureInfo.InvariantCulture)}".Trim() : string.Empty;
        Exec(c, tx, "INSERT INTO song_fts(rowid, title, first_line, body, number) VALUES($id, $title, $first, $body, $number)",
            ("$id", song.Id), ("$title", song.Title), ("$first", song.FirstLine), ("$body", body.ToString()), ("$number", number));
    }

    internal static int Exec(SqliteConnection c, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        using SqliteCommand cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach ((string name, object? value) in args)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return cmd.ExecuteNonQuery();
    }

    internal static T Scalar<T>(SqliteConnection c, string sql) => Scalar<T>(c, null, sql);

    internal static T Scalar<T>(SqliteConnection c, SqliteTransaction? tx, string sql)
    {
        using SqliteCommand cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return (T)Convert.ChangeType(cmd.ExecuteScalar()!, typeof(T), CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"^(?:(?<book>\p{L}[\p{L}\.\-']*)\s*)?(?<num>\d{1,5})$", RegexOptions.CultureInvariant)]
    private static partial Regex NumberQuery();

    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();
}
