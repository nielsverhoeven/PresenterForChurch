// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Pfc.Domain;

namespace Pfc.Storage;

/// <summary>Key/value settings.</summary>
public sealed class SettingsRepository
{
    private readonly LibraryDatabase _db;

    internal SettingsRepository(LibraryDatabase db) => _db = db;

    /// <summary>Value of a setting, or null.</summary>
    public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
        _db.RunAsync(c => Get(c, key), cancellationToken);

    /// <summary>Sets a setting.</summary>
    public Task SetAsync(string key, string value, CancellationToken cancellationToken = default) =>
        _db.RunAsync(c => Put(c, key, value), cancellationToken);

    /// <summary>Removes a setting.</summary>
    public Task DeleteAsync(string key, CancellationToken cancellationToken = default) =>
        _db.RunAsync(c => SongRepository.Exec(c, null, "DELETE FROM setting WHERE key = $k", ("$k", key)), cancellationToken);

    /// <summary>All settings.</summary>
    public Task<IReadOnlyDictionary<string, string>> GetAllAsync(CancellationToken cancellationToken = default) =>
        _db.RunAsync<IReadOnlyDictionary<string, string>>(c =>
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = "SELECT key, value FROM setting";
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                d[r.GetString(0)] = r.GetString(1);
            }

            return d;
        }, cancellationToken);

    internal static string? Get(SqliteConnection c, string key, SqliteTransaction? tx = null)
    {
        using SqliteCommand cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT value FROM setting WHERE key = $k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>Stores a value; null removes the setting.</summary>
    internal static void Put(SqliteConnection c, string key, string? value, SqliteTransaction? tx = null)
    {
        if (value is null)
        {
            SongRepository.Exec(c, tx, "DELETE FROM setting WHERE key = $k", ("$k", key));
            return;
        }

        SongRepository.Exec(c, tx, "INSERT INTO setting(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value", ("$k", key), ("$v", value));
    }
}

/// <summary>Themes.</summary>
public sealed class ThemeRepository
{
    private readonly LibraryDatabase _db;

    internal ThemeRepository(LibraryDatabase db) => _db = db;

    /// <summary>Inserts (id 0) or updates a theme; returns its id.</summary>
    public Task<long> SaveAsync(Theme theme, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return _db.RunAsync(c =>
        {
            if (theme.Id == 0)
            {
                return Insert(c, theme);
            }

            int n = SongRepository.Exec(c, null, "UPDATE theme SET name = $n, json = $j WHERE id = $id", ("$n", theme.Name), ("$j", StorageJson.Serialize(theme)), ("$id", theme.Id));
            return n > 0 ? theme.Id : throw new StorageException($"Theme {theme.Id} does not exist.");
        }, cancellationToken);
    }

    /// <summary>Loads a theme, or null.</summary>
    public Task<Theme?> GetAsync(long id, CancellationToken cancellationToken = default) =>
        _db.RunAsync(c => Read(c, "WHERE id = $id", id).FirstOrDefault(), cancellationToken);

    /// <summary>All themes ordered by name.</summary>
    public Task<IReadOnlyList<Theme>> ListAsync(CancellationToken cancellationToken = default) =>
        _db.RunAsync<IReadOnlyList<Theme>>(c => Read(c, "ORDER BY name COLLATE NOCASE", null).ToList(), cancellationToken);

    /// <summary>Deletes a theme (the last theme cannot be deleted).</summary>
    public Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default) =>
        _db.RunAsync(c =>
        {
            if (SongRepository.Scalar<long>(c, "SELECT COUNT(*) FROM theme") <= 1)
            {
                throw new StorageException("The last theme cannot be deleted.");
            }

            ForgetDefault(c, id);
            return SongRepository.Exec(c, null, "DELETE FROM theme WHERE id = $id", ("$id", id)) > 0;
        }, cancellationToken);

    /// <summary>The default theme (setting, else the first theme, else the built-in one).</summary>
    public Task<Theme> GetDefaultAsync(CancellationToken cancellationToken = default) =>
        _db.RunAsync(c => ResolveDefault(c), cancellationToken);

    /// <summary>Makes a theme the default.</summary>
    public Task SetDefaultAsync(long id, CancellationToken cancellationToken = default) =>
        _db.RunAsync(c => SettingsRepository.Put(c, SettingKeys.DefaultThemeId, id.ToString(CultureInfo.InvariantCulture)), cancellationToken);

    /// <summary>The default themes per kind; a kind without one (or whose theme is gone) is not in it and uses the general default.</summary>
    public Task<IReadOnlyDictionary<ThemeKind, long>> GetKindDefaultsAsync(CancellationToken cancellationToken = default) =>
        _db.RunAsync<IReadOnlyDictionary<ThemeKind, long>>(c =>
        {
            var result = new Dictionary<ThemeKind, long>();
            foreach (ThemeKind kind in Kinds)
            {
                if (long.TryParse(SettingsRepository.Get(c, KindKey(kind)), NumberStyles.None, CultureInfo.InvariantCulture, out long id)
                    && Read(c, "WHERE id = $id", id).Count > 0)
                {
                    result[kind] = id;
                }
            }

            return result;
        }, cancellationToken);

    /// <summary>Makes a theme the default for one kind of item; null = that kind uses the general default again.</summary>
    public Task SetKindDefaultAsync(ThemeKind kind, long? id, CancellationToken cancellationToken = default)
    {
        if (!Kinds.Contains(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        return _db.RunAsync(c => SettingsRepository.Put(c, KindKey(kind), id?.ToString(CultureInfo.InvariantCulture)), cancellationToken);
    }

    private static readonly ThemeKind[] Kinds = [ThemeKind.Song, ThemeKind.Bible, ThemeKind.Presentation];

    private static string KindKey(ThemeKind kind) => SettingKeys.DefaultThemeId + "." + kind.ToString().ToLowerInvariant();

    /// <summary>True when the theme is the default for some kind of item.</summary>
    internal static bool IsKindDefault(SqliteConnection c, long id, SqliteTransaction? tx = null) =>
        Kinds.Any(k => SettingsRepository.Get(c, KindKey(k), tx) == id.ToString(CultureInfo.InvariantCulture));

    /// <summary>Clears the defaults per kind that point to a theme that goes away: SQLite can give its id to a later theme.</summary>
    internal static void ForgetDefault(SqliteConnection c, long id, SqliteTransaction? tx = null)
    {
        foreach (ThemeKind kind in Kinds)
        {
            if (SettingsRepository.Get(c, KindKey(kind), tx) == id.ToString(CultureInfo.InvariantCulture))
            {
                SettingsRepository.Put(c, KindKey(kind), null, tx);
            }
        }
    }

    internal static Theme ResolveDefault(SqliteConnection c, SqliteTransaction? tx = null)
    {
        if (long.TryParse(SettingsRepository.Get(c, SettingKeys.DefaultThemeId, tx), NumberStyles.None, CultureInfo.InvariantCulture, out long id)
            && Read(c, "WHERE id = $id", id, tx).FirstOrDefault() is { } t)
        {
            return t;
        }

        return Read(c, "ORDER BY id LIMIT 1", null, tx).FirstOrDefault() ?? Theme.Default;
    }

    internal static long Insert(SqliteConnection c, Theme theme, SqliteTransaction? tx = null)
    {
        using SqliteCommand cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO theme(name, json) VALUES($n, $j); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$n", theme.Name);
        cmd.Parameters.AddWithValue("$j", StorageJson.Serialize(theme));
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    internal static List<Theme> Read(SqliteConnection c, string tail, long? id, SqliteTransaction? tx = null)
    {
        using SqliteCommand cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id, json FROM theme " + tail;
        if (id is { } v)
        {
            cmd.Parameters.AddWithValue("$id", v);
        }

        var list = new List<Theme>();
        using SqliteDataReader r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(StorageJson.Deserialize<Theme>(r.GetString(1)) with { Id = r.GetInt64(0) });
        }

        return list;
    }
}

/// <summary>A row of the service list.</summary>
public sealed record ServiceSummary(long Id, string Name, DateOnly Date, int ItemCount);

/// <summary>Services (playlists).</summary>
public sealed class ServiceRepository
{
    private readonly LibraryDatabase _db;

    internal ServiceRepository(LibraryDatabase db) => _db = db;

    /// <summary>Inserts (id 0) or updates a service; returns its id.</summary>
    public Task<long> SaveAsync(Service service, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        long now = _db.Now.ToUnixTimeMilliseconds();
        return _db.RunAsync(c => Write(c, null, service, now), cancellationToken);
    }

    /// <summary>
    /// Puts a deleted service back under the id it had, so that everything that names the service by id (the usage log,
    /// the link with the central library) still means this service. Ids are never handed out twice, so the id is free;
    /// when a service with that id exists after all, nothing is written and a <see cref="StorageException"/> is thrown.
    /// </summary>
    public Task<long> RestoreAsync(Service service, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (service.Id <= 0)
        {
            return SaveAsync(service with { Id = 0 }, cancellationToken);
        }

        long now = _db.Now.ToUnixTimeMilliseconds();
        return _db.RunAsync(
            c =>
            {
                int n = SongRepository.Exec(
                    c,
                    null,
                    "INSERT OR IGNORE INTO service(id, name, service_date, items_json, updated_at) VALUES($id, $n, $d, $i, $u)",
                    ("$id", service.Id),
                    ("$n", service.Name),
                    ("$d", service.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    ("$i", StorageJson.Serialize<IReadOnlyList<ServiceItem>>(service.Items)),
                    ("$u", now));
                return n > 0 ? service.Id : throw new StorageException($"Service {service.Id} exists already.");
            },
            cancellationToken);
    }

    /// <summary>Loads a service, or null.</summary>
    public Task<Service?> GetAsync(long id, CancellationToken cancellationToken = default) =>
        _db.RunAsync(c => Read(c, null, "WHERE id = $id", id).FirstOrDefault(), cancellationToken);

    /// <summary>Lists services, newest date first.</summary>
    public Task<IReadOnlyList<ServiceSummary>> ListAsync(CancellationToken cancellationToken = default) =>
        _db.RunAsync<IReadOnlyList<ServiceSummary>>(c =>
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = "SELECT id, name, service_date, json_array_length(items_json) FROM service ORDER BY service_date DESC, id DESC";
            var list = new List<ServiceSummary>();
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new ServiceSummary(r.GetInt64(0), r.GetString(1), DateOnly.ParseExact(r.GetString(2), "yyyy-MM-dd", CultureInfo.InvariantCulture), r.GetInt32(3)));
            }

            return list;
        }, cancellationToken);

    /// <summary>Deletes a service.</summary>
    public Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default) =>
        _db.RunAsync(c => SongRepository.Exec(c, null, "DELETE FROM service WHERE id = $id", ("$id", id)) > 0, cancellationToken);

    internal static long Write(SqliteConnection c, SqliteTransaction? tx, Service service, long now)
    {
        string items = StorageJson.Serialize<IReadOnlyList<ServiceItem>>(service.Items);
        string date = service.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (service.Id == 0)
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO service(name, service_date, items_json, updated_at) VALUES($n, $d, $i, $u); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$n", service.Name);
            cmd.Parameters.AddWithValue("$d", date);
            cmd.Parameters.AddWithValue("$i", items);
            cmd.Parameters.AddWithValue("$u", now);
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        int n = SongRepository.Exec(c, tx, "UPDATE service SET name=$n, service_date=$d, items_json=$i, updated_at=$u WHERE id=$id",
            ("$n", service.Name), ("$d", date), ("$i", items), ("$u", now), ("$id", service.Id));
        return n > 0 ? service.Id : throw new StorageException($"Service {service.Id} does not exist.");
    }

    internal static List<Service> Read(SqliteConnection c, SqliteTransaction? tx, string tail, long? id)
    {
        using SqliteCommand cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id, name, service_date, items_json FROM service " + tail;
        if (id is { } v)
        {
            cmd.Parameters.AddWithValue("$id", v);
        }

        var list = new List<Service>();
        using SqliteDataReader r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new Service
            {
                Id = r.GetInt64(0),
                Name = r.GetString(1),
                Date = DateOnly.ParseExact(r.GetString(2), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                Items = StorageJson.Deserialize<List<ServiceItem>>(r.GetString(3)),
            });
        }

        return list;
    }
}

/// <summary>Paired remote devices. Tokens are never stored, only their SHA-256.</summary>
public sealed class RemoteDeviceRepository
{
    private readonly LibraryDatabase _db;

    internal RemoteDeviceRepository(LibraryDatabase db) => _db = db;

    /// <summary>SHA-256 of a token as lower-case hex.</summary>
    public static string HashToken(string token)
    {
        ArgumentException.ThrowIfNullOrEmpty(token);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    /// <summary>Stores a new device.</summary>
    public Task AddAsync(RemoteDevice device, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        return _db.RunAsync(c => SongRepository.Exec(c, null,
            "INSERT INTO remote_device(id, name, role, token_hash, created_at, last_seen_at, revoked_at) VALUES($id, $n, $r, $h, $c, $l, $v)",
            ("$id", device.Id), ("$n", device.Name), ("$r", device.Role.ToString()), ("$h", device.TokenHash),
            ("$c", device.CreatedAt.ToUnixTimeMilliseconds()), ("$l", device.LastSeenAt?.ToUnixTimeMilliseconds()), ("$v", device.RevokedAt?.ToUnixTimeMilliseconds())), cancellationToken);
    }

    /// <summary>Finds the device that owns <paramref name="token"/> (including revoked ones; check <see cref="RemoteDevice.IsActive"/>).</summary>
    public Task<RemoteDevice?> FindByTokenAsync(string token, CancellationToken cancellationToken = default)
    {
        string hash = HashToken(token);
        return _db.RunAsync(c => Read(c, "WHERE token_hash = $h", ("$h", hash)).FirstOrDefault(), cancellationToken);
    }

    /// <summary>Loads a device, or null.</summary>
    public Task<RemoteDevice?> GetAsync(string id, CancellationToken cancellationToken = default) =>
        _db.RunAsync(c => Read(c, "WHERE id = $id", ("$id", id)).FirstOrDefault(), cancellationToken);

    /// <summary>All devices, newest first.</summary>
    public Task<IReadOnlyList<RemoteDevice>> ListAsync(CancellationToken cancellationToken = default) =>
        _db.RunAsync<IReadOnlyList<RemoteDevice>>(c => Read(c, "ORDER BY created_at DESC", null).ToList(), cancellationToken);

    /// <summary>Records that the device was seen.</summary>
    public Task TouchAsync(string id, DateTimeOffset at, CancellationToken cancellationToken = default) =>
        _db.RunAsync(c => SongRepository.Exec(c, null, "UPDATE remote_device SET last_seen_at = $t WHERE id = $id", ("$t", at.ToUnixTimeMilliseconds()), ("$id", id)), cancellationToken);

    /// <summary>Revokes a device. Returns false when unknown or already revoked.</summary>
    public Task<bool> RevokeAsync(string id, DateTimeOffset at, CancellationToken cancellationToken = default) =>
        _db.RunAsync(c => SongRepository.Exec(c, null, "UPDATE remote_device SET revoked_at = $t WHERE id = $id AND revoked_at IS NULL", ("$t", at.ToUnixTimeMilliseconds()), ("$id", id)) > 0, cancellationToken);

    private static List<RemoteDevice> Read(SqliteConnection c, string tail, (string, object?)? arg)
    {
        using SqliteCommand cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, name, role, token_hash, created_at, last_seen_at, revoked_at FROM remote_device " + tail;
        if (arg is { } a)
        {
            cmd.Parameters.AddWithValue(a.Item1, a.Item2 ?? DBNull.Value);
        }

        var list = new List<RemoteDevice>();
        using SqliteDataReader r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new RemoteDevice(
                r.GetString(0), r.GetString(1), Enum.Parse<RemoteRole>(r.GetString(2)), r.GetString(3),
                DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4)),
                r.IsDBNull(5) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(5)),
                r.IsDBNull(6) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(6))));
        }

        return list;
    }
}
