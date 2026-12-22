// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Microsoft.Data.Sqlite;
using Pfc.Domain;

namespace Pfc.Storage;

/// <summary>The tie between a local item and an item of the central server.</summary>
/// <param name="Kind">Kind of item ("song", "theme", "bible", "media", "service").</param>
/// <param name="LocalKey">Local id as text, the Bible translation id, or the media path relative to the central-media folder.</param>
/// <param name="CentralId">Id of the item on the server.</param>
/// <param name="Revision">Server revision last seen; 0 = unknown, -1 = sent but not confirmed.</param>
/// <param name="ContentHash">Hash of the content at the last sync.</param>
/// <param name="BlobHash">Extra reference of the item (used by the sync engine), or null.</param>
/// <param name="SentHash">Hash of the content that was sent and not yet confirmed, or null.</param>
public sealed record SyncLink(string Kind, string LocalKey, Guid CentralId, long Revision, string ContentHash, string? BlobHash = null, string? SentHash = null);

/// <summary>Sync links and the units of work that change library items together with their links.</summary>
public sealed class SyncRepository
{
    private readonly LibraryDatabase _db;

    internal SyncRepository(LibraryDatabase db) => _db = db;

    /// <summary>The link of a local item, or null.</summary>
    public Task<SyncLink?> GetAsync(string kind, string localKey, CancellationToken cancellationToken = default) =>
        TransactionAsync(s => s.GetLink(kind, localKey), cancellationToken);

    /// <summary>The link of a server item, or null.</summary>
    public Task<SyncLink?> GetByCentralIdAsync(Guid centralId, CancellationToken cancellationToken = default) =>
        TransactionAsync(s => s.GetLinkByCentralId(centralId), cancellationToken);

    /// <summary>All links of one kind.</summary>
    public Task<IReadOnlyList<SyncLink>> ListAsync(string kind, CancellationToken cancellationToken = default) =>
        TransactionAsync(s => s.ListLinks(kind), cancellationToken);

    /// <summary>Stores a link; replaces any link of the same local item or the same server item.</summary>
    public Task UpsertAsync(SyncLink link, CancellationToken cancellationToken = default) =>
        TransactionAsync(s => { s.UpsertLink(link); return true; }, cancellationToken);

    /// <summary>Removes the link of a local item.</summary>
    public Task<bool> DeleteAsync(string kind, string localKey, CancellationToken cancellationToken = default) =>
        TransactionAsync(s => s.DeleteLink(kind, localKey), cancellationToken);

    /// <summary>Removes all links, pending items and local-only marks.</summary>
    public Task DeleteAllAsync(CancellationToken cancellationToken = default) =>
        TransactionAsync(s => { s.DeleteAllLinks(); return true; }, cancellationToken);

    /// <summary>
    /// Runs <paramref name="work"/> in one write transaction off the caller's thread: everything it changes is stored together, or
    /// nothing is (when it throws).
    /// </summary>
    public Task<T> TransactionAsync<T>(Func<SyncSession, T> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return _db.RunAsync(c =>
        {
            using SqliteTransaction tx = c.BeginTransaction();
            T result = work(new SyncSession(c, tx, _db.Now.ToUnixTimeMilliseconds()));
            tx.Commit();
            return result;
        }, cancellationToken);
    }
}

/// <summary>One write transaction over the library, used by the sync engine. Only valid inside <see cref="SyncRepository.TransactionAsync"/>.</summary>
public sealed class SyncSession
{
    private readonly SqliteConnection _c;
    private readonly SqliteTransaction _tx;
    private readonly long _now;

    internal SyncSession(SqliteConnection c, SqliteTransaction tx, long now)
    {
        _c = c;
        _tx = tx;
        _now = now;
    }

    // ------------------------------------------------------------------ songs

    /// <summary>A song, or null.</summary>
    public Song? GetSong(long id) => SongRepository.ReadSongs(_c, "WHERE id = $id", p => p.AddWithValue("$id", id), _tx).FirstOrDefault();

    /// <summary>All songs.</summary>
    public IReadOnlyList<Song> ListSongs() => SongRepository.ReadSongs(_c, "ORDER BY id", null, _tx);

    /// <summary>Inserts (id 0) or updates a song; returns its id.</summary>
    public long SaveSong(Song song)
    {
        ArgumentNullException.ThrowIfNull(song);
        return SongRepository.Upsert(_c, _tx, song, _now).Id;
    }

    /// <summary>Deletes a song.</summary>
    public void DeleteSong(long id)
    {
        Exec("DELETE FROM song_fts WHERE rowid = $id", ("$id", id));
        Exec("DELETE FROM song WHERE id = $id", ("$id", id));
    }

    // ------------------------------------------------------------------ themes

    /// <summary>A theme, or null.</summary>
    public Theme? GetTheme(long id) => ThemeRepository.Read(_c, "WHERE id = $id", id, _tx).FirstOrDefault();

    /// <summary>All themes.</summary>
    public IReadOnlyList<Theme> ListThemes() => ThemeRepository.Read(_c, "ORDER BY id", null, _tx);

    /// <summary>Id of the theme that is the default now.</summary>
    public long DefaultThemeId() => ThemeRepository.ResolveDefault(_c, _tx).Id;

    /// <summary>Inserts (id 0) or updates a theme; returns its id.</summary>
    public long SaveTheme(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (theme.Id == 0)
        {
            return ThemeRepository.Insert(_c, theme, _tx);
        }

        int n = Exec("UPDATE theme SET name = $n, json = $j WHERE id = $id", ("$n", theme.Name), ("$j", StorageJson.Serialize(theme)), ("$id", theme.Id));
        return n > 0 ? theme.Id : throw new StorageException($"Theme {theme.Id} does not exist.");
    }

    /// <summary>Deletes a theme. The caller keeps the default theme and the last theme.</summary>
    public void DeleteTheme(long id)
    {
        ThemeRepository.ForgetDefault(_c, id, _tx);
        Exec("DELETE FROM theme WHERE id = $id", ("$id", id));
    }

    /// <summary>True when the theme is the default for songs, Bible texts or presentations.</summary>
    public bool IsKindDefaultTheme(long id) => ThemeRepository.IsKindDefault(_c, id, _tx);

    // ------------------------------------------------------------------ services and Bibles

    /// <summary>A service, or null.</summary>
    public Service? GetService(long id) => ServiceRepository.Read(_c, _tx, "WHERE id = $id", id).FirstOrDefault();

    /// <summary>All services with their items.</summary>
    public IReadOnlyList<Service> ListServices() => ServiceRepository.Read(_c, _tx, "ORDER BY service_date, id", null);

    /// <summary>Inserts (id 0) or updates a service; returns its id.</summary>
    public long SaveService(Service service)
    {
        ArgumentNullException.ThrowIfNull(service);
        return ServiceRepository.Write(_c, _tx, service, _now);
    }

    /// <summary>Deletes a service.</summary>
    public void DeleteService(long id) => Exec("DELETE FROM service WHERE id = $id", ("$id", id));

    /// <summary>Deletes a Bible translation with its verses.</summary>
    public bool DeleteBible(string translationId) => Exec("DELETE FROM bible WHERE translation_id = $t", ("$t", translationId)) > 0;

    // ------------------------------------------------------------------ links

    /// <summary>The link of a local item, or null.</summary>
    public SyncLink? GetLink(string kind, string localKey) =>
        ReadLinks("WHERE kind = $k AND local_key = $l", ("$k", kind), ("$l", localKey)).FirstOrDefault();

    /// <summary>The link of a server item, or null.</summary>
    public SyncLink? GetLinkByCentralId(Guid centralId) => ReadLinks("WHERE central_id = $c", ("$c", Key(centralId))).FirstOrDefault();

    /// <summary>All links of one kind.</summary>
    public IReadOnlyList<SyncLink> ListLinks(string kind) => ReadLinks("WHERE kind = $k ORDER BY local_key", ("$k", kind));

    /// <summary>Stores a link; replaces any link of the same local item or the same server item.</summary>
    public void UpsertLink(SyncLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        Exec("DELETE FROM sync_link WHERE central_id = $c OR (kind = $k AND local_key = $l)", ("$c", Key(link.CentralId)), ("$k", link.Kind), ("$l", link.LocalKey));
        Exec("INSERT INTO sync_link(kind, local_key, central_id, revision, content_hash, blob_hash, sent_hash) VALUES($k, $l, $c, $r, $h, $b, $s)",
            ("$k", link.Kind), ("$l", link.LocalKey), ("$c", Key(link.CentralId)), ("$r", link.Revision), ("$h", link.ContentHash), ("$b", link.BlobHash),
            ("$s", link.SentHash));
    }

    /// <summary>Removes the link of a local item.</summary>
    public bool DeleteLink(string kind, string localKey) => Exec("DELETE FROM sync_link WHERE kind = $k AND local_key = $l", ("$k", kind), ("$l", localKey)) > 0;

    /// <summary>Forgets the server revisions (another or a restored server); unconfirmed links (-1) stay as they are.</summary>
    public void ResetRevisions() => Exec("UPDATE sync_link SET revision = 0 WHERE revision > 0");

    /// <summary>The highest server revision any link has seen.</summary>
    public long HighestRevision()
    {
        using SqliteCommand cmd = Command("SELECT COALESCE(MAX(revision), 0) FROM sync_link");
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Removes all links, pending items and local-only marks.</summary>
    public void DeleteAllLinks()
    {
        Exec("DELETE FROM sync_link");
        Exec("DELETE FROM sync_pending");
        Exec("DELETE FROM sync_local_only");
    }

    // ------------------------------------------------------------------ pending items and local-only marks

    /// <summary>Remembers a server item that still has to be applied.</summary>
    public void PutPending(Guid centralId, string itemJson) =>
        Exec("INSERT INTO sync_pending(central_id, item_json) VALUES($c, $j) ON CONFLICT(central_id) DO UPDATE SET item_json = excluded.item_json, held = 0",
            ("$c", Key(centralId)), ("$j", itemJson));

    /// <summary>Remembers a server item that this version of the application cannot read: it is not retried until <see cref="ClearHeld"/>.</summary>
    public void HoldPending(Guid centralId, string itemJson) =>
        Exec("INSERT INTO sync_pending(central_id, item_json, held) VALUES($c, $j, 1) ON CONFLICT(central_id) DO UPDATE SET item_json = excluded.item_json, held = 1",
            ("$c", Key(centralId)), ("$j", itemJson));

    /// <summary>Forgets the held items (the application changed and reads the change list again).</summary>
    public void ClearHeld() => Exec("DELETE FROM sync_pending WHERE held = 1");

    /// <summary>Keeps the item pending and counts one more failed attempt; returns the number of failed attempts.</summary>
    public int RecordFailure(Guid centralId, string itemJson)
    {
        Exec("INSERT INTO sync_pending(central_id, item_json, failures) VALUES($c, $j, 1) " +
             "ON CONFLICT(central_id) DO UPDATE SET item_json = excluded.item_json, held = 0, failures = failures + 1",
            ("$c", Key(centralId)), ("$j", itemJson));
        using SqliteCommand cmd = Command("SELECT failures FROM sync_pending WHERE central_id = $c", ("$c", Key(centralId)));
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>The JSON of all pending items that can be tried (held items are left out).</summary>
    public IReadOnlyList<string> ListPending()
    {
        using SqliteCommand cmd = Command("SELECT item_json FROM sync_pending WHERE held = 0 ORDER BY central_id");
        using SqliteDataReader r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read())
        {
            list.Add(r.GetString(0));
        }

        return list;
    }

    /// <summary>True when the server item still has to be applied.</summary>
    public bool IsPending(Guid centralId)
    {
        using SqliteCommand cmd = Command("SELECT 1 FROM sync_pending WHERE central_id = $c", ("$c", Key(centralId)));
        return cmd.ExecuteScalar() is not null;
    }

    /// <summary>Forgets a pending item.</summary>
    public void DeletePending(Guid centralId) => Exec("DELETE FROM sync_pending WHERE central_id = $c", ("$c", Key(centralId)));

    /// <summary>Forgets all pending items.</summary>
    public void ClearPending() => Exec("DELETE FROM sync_pending");

    /// <summary>Marks a local item that must not be sent to the server while it has this content.</summary>
    public void SetLocalOnly(string kind, string localKey, string contentHash) =>
        Exec("INSERT INTO sync_local_only(kind, local_key, content_hash) VALUES($k, $l, $h) ON CONFLICT(kind, local_key) DO UPDATE SET content_hash = excluded.content_hash",
            ("$k", kind), ("$l", localKey), ("$h", contentHash));

    /// <summary>The content hash of the local-only mark, or null.</summary>
    public string? GetLocalOnly(string kind, string localKey)
    {
        using SqliteCommand cmd = Command("SELECT content_hash FROM sync_local_only WHERE kind = $k AND local_key = $l", ("$k", kind), ("$l", localKey));
        return cmd.ExecuteScalar() as string;
    }

    // ------------------------------------------------------------------ settings

    /// <summary>Value of a setting, or null.</summary>
    public string? GetSetting(string key) => SettingsRepository.Get(_c, key, _tx);

    /// <summary>Sets a setting.</summary>
    public void SetSetting(string key, string value) => SettingsRepository.Put(_c, key, value, _tx);

    /// <summary>Removes a setting.</summary>
    public void DeleteSetting(string key) => Exec("DELETE FROM setting WHERE key = $k", ("$k", key));

    private static string Key(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    private int Exec(string sql, params (string Name, object? Value)[] args) => SongRepository.Exec(_c, _tx, sql, args);

    private SqliteCommand Command(string sql, params (string Name, object? Value)[] args)
    {
        SqliteCommand cmd = _c.CreateCommand();
        cmd.Transaction = _tx;
        cmd.CommandText = sql;
        foreach ((string name, object? value) in args)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return cmd;
    }

    private List<SyncLink> ReadLinks(string tail, params (string Name, object? Value)[] args)
    {
        using SqliteCommand cmd = Command("SELECT kind, local_key, central_id, revision, content_hash, blob_hash, sent_hash FROM sync_link " + tail, args);
        using SqliteDataReader r = cmd.ExecuteReader();
        var list = new List<SyncLink>();
        while (r.Read())
        {
            list.Add(new SyncLink(r.GetString(0), r.GetString(1), Guid.Parse(r.GetString(2), CultureInfo.InvariantCulture), r.GetInt64(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6)));
        }

        return list;
    }
}
