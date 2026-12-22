// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.Data.Sqlite;
using Pfc.Storage;

namespace Pfc.Storage.Tests;

public class SyncRepositoryTests
{
    [Fact]
    public async Task Version_3_libraries_get_the_sync_tables()
    {
        string file = Path.Combine(Path.GetTempPath(), "pfc-mig4-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using (var c = new SqliteConnection($"Data Source={file}"))
            {
                c.Open();
                Migrations.Apply(c, target: 3);
                Assert.Equal(3, Migrations.CurrentVersion(c));
            }

            SqliteConnection.ClearAllPools();
            using LibraryDatabase db = await LibraryDatabase.OpenAsync(file);
            Assert.True(Migrations.Latest >= 4);
            await db.Sync.UpsertAsync(new SyncLink("song", "1", Guid.NewGuid(), 1, "h"));
            Assert.Single(await db.Sync.ListAsync("song"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
    }

    [Fact]
    public async Task Links_are_unique_per_local_and_per_server_item()
    {
        await using var t = await TestDb.CreateAsync();
        SyncRepository sync = t.Db.Sync;
        Guid a = Guid.NewGuid();
        Guid b = Guid.NewGuid();
        await sync.UpsertAsync(new SyncLink("song", "1", a, 1, "h1", "x"));
        Assert.Equal(new SyncLink("song", "1", a, 1, "h1", "x"), await sync.GetAsync("song", "1"));
        Assert.Equal("1", (await sync.GetByCentralIdAsync(a))!.LocalKey);

        await sync.UpsertAsync(new SyncLink("song", "2", a, 2, "h2")); // the server item moved to another local item
        Assert.Null(await sync.GetAsync("song", "1"));
        await sync.UpsertAsync(new SyncLink("song", "2", b, 3, "h3")); // the local item got another server item
        Assert.Null(await sync.GetByCentralIdAsync(a));
        Assert.Equal(b, Assert.Single(await sync.ListAsync("song")).CentralId);

        Assert.True(await sync.DeleteAsync("song", "2"));
        await sync.UpsertAsync(new SyncLink("theme", "1", a, 1, "h"));
        await sync.DeleteAllAsync();
        Assert.Empty(await sync.ListAsync("theme"));
    }

    [Fact]
    public async Task Sent_hashes_failures_and_held_items_are_kept()
    {
        await using var t = await TestDb.CreateAsync();
        Guid a = Guid.NewGuid();
        Guid b = Guid.NewGuid();
        await t.Db.Sync.UpsertAsync(new SyncLink("song", "1", a, 7, "h", SentHash: "sent"));
        Assert.Equal("sent", (await t.Db.Sync.GetAsync("song", "1"))!.SentHash);

        await t.Db.Sync.TransactionAsync(s =>
        {
            Assert.Equal(7, s.HighestRevision());
            Assert.Equal(1, s.RecordFailure(a, "a"));
            s.PutPending(a, "a2");
            Assert.Equal(2, s.RecordFailure(a, "a3"));
            s.HoldPending(b, "b");
            Assert.Equal(["a3"], s.ListPending());
            Assert.True(s.IsPending(b));
            s.ClearHeld();
            Assert.False(s.IsPending(b));
            s.DeletePending(a);
            Assert.Equal(1, s.RecordFailure(a, "a"));
            return true;
        });
    }

    [Fact]
    public async Task An_item_and_its_link_are_stored_together_or_not_at_all()
    {
        await using var t = await TestDb.CreateAsync();
        Guid id = Guid.NewGuid();
        await Assert.ThrowsAsync<InvalidOperationException>(() => t.Db.Sync.TransactionAsync<bool>(s =>
        {
            long song = s.SaveSong(TestDb.Song("Half done"));
            s.UpsertLink(new SyncLink("song", song.ToString(System.Globalization.CultureInfo.InvariantCulture), id, 1, "h"));
            throw new InvalidOperationException("stop");
        }));
        Assert.Equal(0, await t.Db.Songs.CountAsync());
        Assert.Null(await t.Db.Sync.GetByCentralIdAsync(id));

        long saved = await t.Db.Sync.TransactionAsync(s =>
        {
            long song = s.SaveSong(TestDb.Song("Whole"));
            long theme = s.SaveTheme(Pfc.Domain.Theme.Default with { Name = "Other" });
            Assert.Equal(2, s.ListThemes().Count);
            Assert.NotEqual(theme, s.DefaultThemeId());
            s.PutPending(id, "{}");
            Assert.True(s.IsPending(id));
            s.SetLocalOnly("song", "1", "h");
            Assert.Equal("h", s.GetLocalOnly("song", "1"));
            return song;
        });
        Assert.Equal("Whole", (await t.Db.Songs.GetAsync(saved))!.Title);
        Assert.Single(await t.Db.Songs.SearchAsync("Whole"));
    }
}
