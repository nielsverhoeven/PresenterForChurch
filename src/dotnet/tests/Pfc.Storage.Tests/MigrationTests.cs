// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.Data.Sqlite;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Storage.Tests;

public class MigrationTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), "pfc-mig-" + Guid.NewGuid().ToString("N") + ".db");

    private static void Cleanup(string file)
    {
        SqliteConnection.ClearAllPools();
        foreach (string f in Directory.GetFiles(Path.GetDirectoryName(file)!, Path.GetFileName(file) + "*"))
        {
            File.Delete(f);
        }
    }

    [Fact]
    public async Task NewLibraryIsAtLatestVersionInWalMode()
    {
        await using var t = await TestDb.CreateAsync();
        using var c = new SqliteConnection($"Data Source={t.Path}");
        c.Open();
        Assert.Equal(Migrations.Latest, Migrations.CurrentVersion(c));
        using SqliteCommand cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode";
        Assert.Equal("wal", cmd.ExecuteScalar());
    }

    [Fact]
    public async Task MigratesAnOlderDatabaseForwardAndKeepsData()
    {
        string file = TempFile();
        try
        {
            using (var c = new SqliteConnection($"Data Source={file}"))
            {
                c.Open();
                Migrations.Apply(c, target: 1);
                Assert.Equal(1, Migrations.CurrentVersion(c));
                using SqliteCommand cmd = c.CreateCommand();
                cmd.CommandText = "INSERT INTO song(title, sections_json, created_at, updated_at) VALUES('Old Song', '[{\"Kind\":\"Verse\",\"Number\":1,\"Lines\":[\"legacy placeholder words\"],\"CustomName\":null}]', 0, 0)";
                cmd.ExecuteNonQuery();
                cmd.CommandText = "INSERT INTO setting(key, value) VALUES('k','v')";
                cmd.ExecuteNonQuery();
            }

            SqliteConnection.ClearAllPools();
            using LibraryDatabase db = await LibraryDatabase.OpenAsync(file);
            Assert.Equal("v", await db.Settings.GetAsync("k"));
            Assert.Equal(1, await db.Songs.CountAsync());
            // The v3 migration back-filled the full-text index for existing rows.
            Assert.Single(await db.Songs.SearchAsync("legacy placeholder"));
            Assert.True(await db.Usage.LogAsync(new SongUsage(1, "Old Song", null, 1, DateTimeOffset.UtcNow))); // v2 tables exist
        }
        finally
        {
            Cleanup(file);
        }
    }

    [Fact]
    public async Task ReopeningIsANoOp()
    {
        string file = TempFile();
        try
        {
            using (LibraryDatabase db = await LibraryDatabase.OpenAsync(file))
            {
                await db.Settings.SetAsync("a", "1");
            }

            using LibraryDatabase again = await LibraryDatabase.OpenAsync(file);
            Assert.Equal("1", await again.Settings.GetAsync("a"));
            Assert.Single(await again.Themes.ListAsync()); // the default theme was seeded once
        }
        finally
        {
            Cleanup(file);
        }
    }

    [Fact]
    public async Task RefusesADatabaseFromTheFuture()
    {
        string file = TempFile();
        try
        {
            using (var c = new SqliteConnection($"Data Source={file}"))
            {
                c.Open();
                using SqliteCommand cmd = c.CreateCommand();
                cmd.CommandText = $"PRAGMA user_version = {Migrations.Latest + 5}";
                cmd.ExecuteNonQuery();
            }

            SqliteConnection.ClearAllPools();
            StorageException ex = await Assert.ThrowsAsync<StorageException>(() => LibraryDatabase.OpenAsync(file));
            Assert.Contains("Update the application", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            Cleanup(file);
        }
    }

    [Fact]
    public void MigrationsAreForwardOnlyAndIdempotent()
    {
        string file = TempFile();
        try
        {
            using var c = new SqliteConnection($"Data Source={file}");
            c.Open();
            Migrations.Apply(c);
            Migrations.Apply(c);
            Migrations.Apply(c, target: 1); // asking for an older target does nothing
            Assert.Equal(Migrations.Latest, Migrations.CurrentVersion(c));
        }
        finally
        {
            Cleanup(file);
        }
    }
}
