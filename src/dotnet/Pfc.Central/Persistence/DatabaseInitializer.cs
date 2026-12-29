// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Pfc.Central.Persistence;

/// <summary>Creates the schema and the rows the server cannot do without.</summary>
public sealed class DatabaseInitializer(IDbContextFactory<CentralDbContext> contexts)
{
    /// <summary>Key of the schema version.</summary>
    public const string SchemaKey = "schema";

    /// <summary>Key of the server id.</summary>
    public const string ServerIdKey = "server_id";

    /// <summary>Key of the revision counter.</summary>
    public const string RevisionKey = "revision";

    /// <summary>Key of the hash of the one-time setup code.</summary>
    public const string SetupCodeKey = "setup_code_hash";

    /// <summary>Key of the preferred language of the church.</summary>
    public const string LanguageKey = "language";

    private const int SchemaVersion = 5;

    private const string CreatePhotosSqlite =
        "CREATE TABLE user_photos (\"UserId\" TEXT NOT NULL CONSTRAINT \"PK_user_photos\" PRIMARY KEY, \"Content\" BLOB NOT NULL, "
        + "CONSTRAINT \"FK_user_photos_users_UserId\" FOREIGN KEY (\"UserId\") REFERENCES users (\"Id\") ON DELETE CASCADE)";

    private const string CreatePhotosPostgres =
        "CREATE TABLE user_photos (\"UserId\" uuid NOT NULL CONSTRAINT \"PK_user_photos\" PRIMARY KEY, \"Content\" bytea NOT NULL, "
        + "CONSTRAINT \"FK_user_photos_users_UserId\" FOREIGN KEY (\"UserId\") REFERENCES users (\"Id\") ON DELETE CASCADE)";

    private const string ApiKeysTable =
        "CREATE TABLE api_keys (\"Id\" TEXT NOT NULL CONSTRAINT \"PK_api_keys\" PRIMARY KEY, \"UserId\" {uuid} NOT NULL, \"Name\" TEXT NOT NULL, "
        + "\"KeyHash\" TEXT NOT NULL, \"Start\" TEXT NOT NULL, \"CanWrite\" {bool} NOT NULL, \"CreatedAt\" {long} NOT NULL, \"ExpiresAt\" {long} NULL, "
        + "\"LastUsedAt\" {long} NULL, "
        + "CONSTRAINT \"FK_api_keys_users_UserId\" FOREIGN KEY (\"UserId\") REFERENCES users (\"Id\") ON DELETE CASCADE)";

    private static readonly string CreateApiKeysSqlite = ApiKeysTable.Replace("{uuid}", "TEXT", StringComparison.Ordinal)
        .Replace("{bool}", "INTEGER", StringComparison.Ordinal).Replace("{long}", "INTEGER", StringComparison.Ordinal);

    private static readonly string CreateApiKeysPostgres = ApiKeysTable.Replace("{uuid}", "uuid", StringComparison.Ordinal)
        .Replace("{bool}", "boolean", StringComparison.Ordinal).Replace("{long}", "bigint", StringComparison.Ordinal);

    private static readonly string Latest = SchemaVersion.ToString(CultureInfo.InvariantCulture);

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        await db.Database.EnsureCreatedAsync(cancellationToken);

        // Upgrades: EnsureCreated only makes a new database. A later version adds hand-written, provider-neutral steps here, each
        // guarded by the stored "schema" value ("if 1: add the column, set 2"), run in order inside a transaction. A new database
        // is created by EnsureCreated at the newest model and gets the newest version directly.
        ServerState? schema = await db.State.FindAsync([SchemaKey], cancellationToken);
        if (schema is null)
        {
            db.State.Add(new ServerState { Key = SchemaKey, Value = Latest });
            db.State.Add(new ServerState { Key = ServerIdKey, Value = Guid.NewGuid().ToString() });
            db.State.Add(new ServerState { Key = RevisionKey, Value = "0" });
            await db.SaveChangesAsync(cancellationToken);
        }
        else if (!int.TryParse(schema.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int version) || version is < 1 or > SchemaVersion)
        {
            throw new InvalidOperationException($"The database has schema version {schema.Value}; this server knows version {SchemaVersion}. Run a newer server.");
        }
        else if (version < SchemaVersion)
        {
            await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            if (version < 2)
            {
                // 2: users.EmailVerified.
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE users ADD COLUMN \"EmailVerified\" boolean NULL", cancellationToken);
            }

            if (version < 3)
            {
                // 3: profile photos. The column types are those that EnsureCreated gives a new database.
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE users ADD COLUMN \"PhotoVersion\" text NULL", cancellationToken);
                await db.Database.ExecuteSqlRawAsync(db.Database.IsNpgsql() ? CreatePhotosPostgres : CreatePhotosSqlite, cancellationToken);
            }

            if (version < 4)
            {
                // 4: the own language of a person. The church's language is a server_state row and needs no step.
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE users ADD COLUMN \"Language\" text NULL", cancellationToken);
            }

            if (version < 5)
            {
                // 5: API keys.
                await db.Database.ExecuteSqlRawAsync(db.Database.IsNpgsql() ? CreateApiKeysPostgres : CreateApiKeysSqlite, cancellationToken);
                await db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX \"IX_api_keys_KeyHash\" ON api_keys (\"KeyHash\")", cancellationToken);
                await db.Database.ExecuteSqlRawAsync("CREATE INDEX \"IX_api_keys_UserId\" ON api_keys (\"UserId\")", cancellationToken);
            }

            schema.Value = Latest;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
    }
}
