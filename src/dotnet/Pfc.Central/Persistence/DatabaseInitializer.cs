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

    private const int SchemaVersion = 4;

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
            db.State.Add(new ServerState { Key = SchemaKey, Value = SchemaVersion.ToString(CultureInfo.InvariantCulture) });
            db.State.Add(new ServerState { Key = ServerIdKey, Value = Guid.NewGuid().ToString() });
            db.State.Add(new ServerState { Key = RevisionKey, Value = "0" });
            await db.SaveChangesAsync(cancellationToken);
        }
        else if (int.TryParse(schema.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int version) && version >= 1 && version < SchemaVersion)
        {
            // Every step in turn, so that a database of any earlier version ends at the newest.
            await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            if (version < 2)
            {
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE users ADD COLUMN \"EmailVerified\" boolean NULL", cancellationToken);
            }

            if (version < 4)
            {
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE users ADD COLUMN \"Language\" text NULL", cancellationToken);
            }

            schema.Value = SchemaVersion.ToString(CultureInfo.InvariantCulture);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        else if (schema.Value != SchemaVersion.ToString(CultureInfo.InvariantCulture))
        {
            throw new InvalidOperationException($"The database has schema version {schema.Value}; this server knows version {SchemaVersion}. Run a newer server.");
        }
    }
}
