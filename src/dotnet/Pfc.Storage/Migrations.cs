// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.Data.Sqlite;
using Pfc.Domain;

namespace Pfc.Storage;

/// <summary>Versioned, forward-only schema migrations. The applied version is kept in <c>PRAGMA user_version</c>.</summary>
public static class Migrations
{
    private sealed record Step(int Version, string Sql, Action<SqliteConnection, SqliteTransaction>? After = null);

    private static readonly Step[] Steps =
    [
        new(1, """
            CREATE TABLE song(
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              title TEXT NOT NULL,
              authors_json TEXT NOT NULL DEFAULT '[]',
              copyright TEXT,
              ccli_number TEXT,
              songbook TEXT,
              songbook_key TEXT,
              songbook_number INTEGER,
              language TEXT,
              sections_json TEXT NOT NULL,
              arrangements_json TEXT NOT NULL DEFAULT '[]',
              default_arrangement TEXT,
              source_key TEXT,
              created_at INTEGER NOT NULL,
              updated_at INTEGER NOT NULL);
            CREATE UNIQUE INDEX ux_song_source_key ON song(source_key) WHERE source_key IS NOT NULL;
            CREATE INDEX ix_song_songbook ON song(songbook_number, songbook_key);
            CREATE TABLE bible(
              translation_id TEXT PRIMARY KEY,
              name TEXT NOT NULL,
              language TEXT NOT NULL,
              licence_note TEXT);
            CREATE TABLE bible_verse(
              translation_id TEXT NOT NULL REFERENCES bible(translation_id) ON DELETE CASCADE,
              book INTEGER NOT NULL,
              chapter INTEGER NOT NULL,
              verse INTEGER NOT NULL,
              text TEXT NOT NULL,
              PRIMARY KEY(translation_id, book, chapter, verse)) WITHOUT ROWID;
            CREATE TABLE theme(
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              name TEXT NOT NULL,
              json TEXT NOT NULL);
            CREATE TABLE service(
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              name TEXT NOT NULL,
              service_date TEXT NOT NULL,
              items_json TEXT NOT NULL,
              updated_at INTEGER NOT NULL);
            CREATE TABLE setting(
              key TEXT PRIMARY KEY,
              value TEXT NOT NULL) WITHOUT ROWID;
            """),
        new(2, """
            CREATE TABLE usage_log(
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              song_id INTEGER NOT NULL,
              title TEXT NOT NULL,
              ccli_number TEXT,
              service_id INTEGER NOT NULL,
              used_at INTEGER NOT NULL);
            CREATE UNIQUE INDEX ux_usage_song_service ON usage_log(song_id, service_id) WHERE service_id > 0;
            CREATE INDEX ix_usage_time ON usage_log(used_at);
            CREATE TABLE remote_device(
              id TEXT PRIMARY KEY,
              name TEXT NOT NULL,
              role TEXT NOT NULL,
              token_hash TEXT NOT NULL UNIQUE,
              created_at INTEGER NOT NULL,
              last_seen_at INTEGER,
              revoked_at INTEGER);
            """),
        new(3, """
            CREATE VIRTUAL TABLE song_fts USING fts5(
              title, first_line, body, number,
              tokenize = 'unicode61 remove_diacritics 2',
              prefix = '2 3 4');
            """, BackfillSongSearch),
        new(4, """
            CREATE TABLE sync_link(
              kind TEXT NOT NULL,
              local_key TEXT NOT NULL,
              central_id TEXT NOT NULL,
              revision INTEGER NOT NULL,
              content_hash TEXT NOT NULL,
              blob_hash TEXT,
              PRIMARY KEY(kind, local_key));
            CREATE UNIQUE INDEX ux_sync_link_central ON sync_link(central_id);
            CREATE TABLE sync_pending(
              central_id TEXT PRIMARY KEY,
              item_json TEXT NOT NULL) WITHOUT ROWID;
            CREATE TABLE sync_local_only(
              kind TEXT NOT NULL,
              local_key TEXT NOT NULL,
              content_hash TEXT NOT NULL,
              PRIMARY KEY(kind, local_key)) WITHOUT ROWID;
            """),
        new(5, """
            ALTER TABLE sync_link ADD COLUMN sent_hash TEXT;
            ALTER TABLE sync_pending ADD COLUMN failures INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE sync_pending ADD COLUMN held INTEGER NOT NULL DEFAULT 0;
            """),
    ];

    /// <summary>The newest schema version this build knows.</summary>
    public static int Latest => Steps[^1].Version;

    /// <summary>The schema version of an open database.</summary>
    public static int CurrentVersion(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        return Convert.ToInt32(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Applies all migrations up to <paramref name="target"/> (default: latest), each in its own transaction.</summary>
    /// <exception cref="StorageException">The database was written by a newer version.</exception>
    public static void Apply(SqliteConnection connection, int? target = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        int current = CurrentVersion(connection);
        if (current > Latest)
        {
            throw new StorageException($"The library has schema version {current}, but this version of the application only knows up to {Latest}. Update the application.");
        }

        int goal = target ?? Latest;
        foreach (Step step in Steps.Where(s => s.Version > current && s.Version <= goal))
        {
            using SqliteTransaction tx = connection.BeginTransaction();
            using (SqliteCommand cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = step.Sql;
                cmd.ExecuteNonQuery();
            }

            step.After?.Invoke(connection, tx);
            using (SqliteCommand cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = $"PRAGMA user_version = {step.Version}";
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    private static void BackfillSongSearch(SqliteConnection connection, SqliteTransaction tx)
    {
        var songs = new List<(long Id, string Title, string? Songbook, int? Number, string Sections)>();
        using (SqliteCommand read = connection.CreateCommand())
        {
            read.Transaction = tx;
            read.CommandText = "SELECT id, title, songbook, songbook_number, sections_json FROM song";
            using SqliteDataReader r = read.ExecuteReader();
            while (r.Read())
            {
                songs.Add((r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetInt32(3), r.GetString(4)));
            }
        }

        foreach (var s in songs)
        {
            var sections = StorageJson.Deserialize<List<SongSection>>(s.Sections);
            var song = new Song { Id = s.Id, Title = s.Title, Songbook = s.Songbook, SongbookNumber = s.Number, Sections = sections };
            SongRepository.WriteSearchRow(connection, tx, song);
        }
    }
}
