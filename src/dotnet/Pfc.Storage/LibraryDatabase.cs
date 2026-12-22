// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.Data.Sqlite;
using Pfc.Domain;

namespace Pfc.Storage;

/// <summary>
/// The PfC library: one SQLite file in WAL mode. All repository methods are asynchronous and run off the caller's thread.
/// Nothing here may be called from the cue path (boundary rule G-5); <c>Pfc.Show</c> works on in-memory snapshots.
/// </summary>
public sealed class LibraryDatabase : IDisposable
{
    private readonly string _connectionString;
    private readonly TimeProvider _time;

    private LibraryDatabase(string path, TimeProvider time)
    {
        Path = path;
        _time = time;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
            ForeignKeys = true,
        }.ToString();
        Songs = new SongRepository(this);
        Bibles = new BibleRepository(this);
        Themes = new ThemeRepository(this);
        Services = new ServiceRepository(this);
        Settings = new SettingsRepository(this);
        Usage = new UsageRepository(this);
        Devices = new RemoteDeviceRepository(this);
        Sync = new SyncRepository(this);
    }

    /// <summary>Path of the library file.</summary>
    public string Path { get; }

    /// <summary>Songs and search.</summary>
    public SongRepository Songs { get; }

    /// <summary>Bible translations and passages.</summary>
    public BibleRepository Bibles { get; }

    /// <summary>Themes.</summary>
    public ThemeRepository Themes { get; }

    /// <summary>Services (playlists).</summary>
    public ServiceRepository Services { get; }

    /// <summary>Key/value settings.</summary>
    public SettingsRepository Settings { get; }

    /// <summary>CCLI usage log and reports.</summary>
    public UsageRepository Usage { get; }

    /// <summary>Paired remote devices.</summary>
    public RemoteDeviceRepository Devices { get; }

    /// <summary>Links between local items and the items of a central server.</summary>
    public SyncRepository Sync { get; }

    internal DateTimeOffset Now => _time.GetUtcNow();

    /// <summary>Opens (and creates or migrates) the library at <paramref name="path"/>.</summary>
    /// <param name="path">File path of the library.</param>
    /// <param name="timeProvider">Clock, for tests.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public static async Task<LibraryDatabase> OpenAsync(string path, TimeProvider? timeProvider = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string? dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var db = new LibraryDatabase(path, timeProvider ?? TimeProvider.System);
        try
        {
            await db.RunAsync(c =>
            {
                using (SqliteCommand wal = c.CreateCommand())
                {
                    wal.CommandText = "PRAGMA journal_mode=WAL";
                    wal.ExecuteScalar();
                }

                Migrations.Apply(c);
                SeedDefaultTheme(c);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            db.Dispose();
            throw;
        }

        return db;
    }

    /// <summary>Releases pooled connections so the file can be deleted.</summary>
    public void Dispose() => SqliteConnection.ClearPool(new SqliteConnection(_connectionString));

    internal SqliteConnection OpenConnection()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        using SqliteCommand cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000;";
        cmd.ExecuteNonQuery();
        return c;
    }

    internal Task<T> RunAsync<T>(Func<SqliteConnection, T> work, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            using SqliteConnection c = OpenConnection();
            return work(c);
        }, ct);

    internal Task RunAsync(Action<SqliteConnection> work, CancellationToken ct = default) =>
        RunAsync<object?>(c => { work(c); return null; }, ct);

    private static void SeedDefaultTheme(SqliteConnection c)
    {
        using SqliteCommand count = c.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM theme";
        if (Convert.ToInt64(count.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) > 0)
        {
            return;
        }

        long id = ThemeRepository.Insert(c, Theme.Default);
        SettingsRepository.Put(c, SettingKeys.DefaultThemeId, id.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Fetches everything a service needs (songs, passages, themes, licence number) and compiles it into slides.
    /// The result is an in-memory snapshot that can be given to <c>ShowController</c> without further I/O.
    /// </summary>
    public async Task<CompiledService> CompileServiceAsync(Service service, CancellationToken cancellationToken = default)
    {
        PrefetchedServiceContent content = await PrefetchedServiceContent.LoadAsync(this, service, cancellationToken).ConfigureAwait(false);
        return ServiceCompiler.Compile(service, content);
    }
}

/// <summary>Well-known keys of the settings table.</summary>
public static class SettingKeys
{
    /// <summary>The church's CCLI licence number.</summary>
    public const string CcliLicenceNumber = "ccli.licence_number";

    /// <summary>Id of the default theme.</summary>
    public const string DefaultThemeId = "default_theme_id";

    /// <summary>Lyric lines at a time on the audience output (<see cref="SongLines.Parse"/>).</summary>
    public const string SongLinesAudience = "outputs.lines_audience";

    /// <summary>Lyric lines at a time on the stream output.</summary>
    public const string SongLinesStream = "outputs.lines_stream";

    /// <summary>Lyric lines at a time on the stage output.</summary>
    public const string SongLinesStage = "outputs.lines_stage";
}
