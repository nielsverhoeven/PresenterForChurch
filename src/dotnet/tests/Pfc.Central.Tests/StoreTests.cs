// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Contracts;
using Pfc.Central.Services;

namespace Pfc.Central.Tests;

public sealed class StoreTests
{
    public static TheoryData<string> AllProviders => Providers.All;

    private static LibraryStore Store(CentralFactory server) => server.Get<LibraryStore>();

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Parallel_writes_get_distinct_consecutive_revisions(string provider)
    {
        await using var server = new CentralFactory(provider);
        LibraryStore store = Store(server);

        UpsertResult[] results = await Task.WhenAll(Enumerable.Range(0, 50).Select(i =>
            Task.Run(() => store.UpsertAsync(ItemKinds.Song, null, CentralFactory.Song($"Song {i}"), null, "test"))));

        Assert.Equal(Enumerable.Range(1, 50).Select(i => (long)i), results.Select(r => r.Item!.Revision).Order());
        Assert.Equal(50, await store.LatestRevisionAsync());
        Assert.Equal(50, (await store.CountByKindAsync())[ItemKinds.Song]);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Expected_revision_guards_concurrent_edits(string provider)
    {
        await using var server = new CentralFactory(provider);
        LibraryStore store = Store(server);
        var changes = new List<long>();
        store.Changed += (_, e) => changes.Add(e.Revision);

        UpsertResult created = await store.UpsertAsync(ItemKinds.Song, null, CentralFactory.Song("One"), null, "a", expectedRevision: 0);
        Guid id = created.Item!.Id;
        Assert.Equal(UpsertStatus.Saved, created.Status);
        Assert.Equal(UpsertStatus.Unchanged, (await store.UpsertAsync(ItemKinds.Song, id, CentralFactory.Song("One"), null, "b", 99)).Status);
        UpsertResult stale = await store.UpsertAsync(ItemKinds.Song, id, CentralFactory.Song("Two"), null, "b", expectedRevision: 0);
        Assert.Equal((UpsertStatus.Conflict, "One"), (stale.Status, stale.Item!.Name));
        Assert.Equal(UpsertStatus.Saved, (await store.UpsertAsync(ItemKinds.Song, id, CentralFactory.Song("Two"), null, "b", 1)).Status);
        Assert.Null((await store.UpsertAsync(ItemKinds.Song, Guid.NewGuid(), CentralFactory.Song("No"), null, "b", 5)).Item);

        Assert.Equal(UpsertStatus.Conflict, (await store.DeleteAsync(id, "a", expectedRevision: 1)).Status);
        UpsertResult removed = await store.DeleteAsync(id, "a", expectedRevision: 2);
        Assert.Equal((UpsertStatus.Saved, true, 3L, string.Empty), (removed.Status, removed.Item!.Deleted, removed.Item.Revision, removed.Item.PayloadJson));
        Assert.Equal(UpsertStatus.Unchanged, (await store.DeleteAsync(id, "a")).Status);
        Assert.Equal(UpsertStatus.Conflict, (await store.DeleteAsync(Guid.NewGuid(), "a")).Status);

        // Writing again brings it back.
        Assert.Equal(UpsertStatus.Saved, (await store.UpsertAsync(ItemKinds.Song, id, CentralFactory.Song("Two"), null, "a", 3)).Status);
        Assert.Equal([1L, 2, 3, 4], changes);

        var audit = (await server.Get<AuditLog>().ListAsync(0, 10)).Items.Where(a => a.Kind == ItemKinds.Song).ToList();
        Assert.Equal(["created", "deleted", "updated", "created"], audit.Select(a => a.Action));
        Assert.DoesNotContain(audit, a => a.ItemName!.Contains("Placeholder", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Search_ignores_case_and_diacritics_and_pages(string provider)
    {
        await using var server = new CentralFactory(provider);
        LibraryStore store = Store(server);
        SongPayload song = CentralFactory.Song("Zébra crossing", "Über the placeholder hill") with { Songbook = "Book", SongbookNumber = 12 };
        await store.UpsertAsync(ItemKinds.Song, null, song, null, "test");
        await store.UpsertAsync(ItemKinds.Song, null, CentralFactory.Song("apple"), null, "test");
        await store.UpsertAsync(ItemKinds.Song, null, CentralFactory.Song("Banana"), null, "test");
        await store.UpsertAsync(ItemKinds.Theme, null, ThemePayload.From(Pfc.Domain.Theme.Default), null, "test");

        foreach (string query in new[] { "ZEBRA", "zébra cross", "uber the", "book 12" })
        {
            Assert.Equal("Zébra crossing", Assert.Single((await store.ListAsync(ItemKinds.Song, query)).Items).Name);
        }

        // A query without letters or digits is no filter.
        Assert.Equal(3, (await store.ListAsync(ItemKinds.Song, "%_")).Total);
        PagedList<LibraryEntry> page = await store.ListAsync(ItemKinds.Song, page: 1, pageSize: 2);
        Assert.Equal((3, "Zébra crossing"), (page.Total, Assert.Single(page.Items).Name));
        Assert.Equal(["apple", "Banana"], (await store.ListAsync(ItemKinds.Song, pageSize: 2)).Items.Select(i => i.Name));

        Guid apple = (await store.ListAsync(ItemKinds.Song, "apple")).Items[0].Id;
        await store.DeleteAsync(apple, "test");
        Assert.Empty((await store.ListAsync(ItemKinds.Song, "apple")).Items);
        Assert.True(Assert.Single((await store.ListAsync(ItemKinds.Song, "apple", includeDeleted: true)).Items).Deleted);
        Assert.Equal(2, (await store.GetManyAsync([apple, apple, page.Items[0].Id, Guid.NewGuid()])).Count);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Payloads_are_validated_and_canonical(string provider)
    {
        await using var server = new CentralFactory(provider);
        LibraryStore store = Store(server);
        async Task Refused(string code, string kind, object payload, string? blob = null) =>
            Assert.Equal(code, (await Assert.ThrowsAsync<CentralException>(() => store.UpsertAsync(kind, null, payload, blob, "test"))).Code);

        await Refused(ErrorCodes.InvalidPayload, ItemKinds.Song, new SongPayload { Title = "  " });
        await Refused(ErrorCodes.InvalidPayload, ItemKinds.Song, new SongPayload { Title = "x", Sections = [null!] });
        await Refused(ErrorCodes.InvalidPayload, ItemKinds.Song, new ServicePayload { Name = "x" });
        await Refused(ErrorCodes.InvalidPayload, ItemKinds.Theme, new ThemePayload(null!));
        await Refused(ErrorCodes.InvalidPayload, ItemKinds.Service, new ServicePayload());
        await Refused(ErrorCodes.InvalidPayload, ItemKinds.Song, CentralFactory.Song("x"), CentralFactory.HashOf([1]));
        await Refused(ErrorCodes.BlobMissing, ItemKinds.Bible, new BiblePayload("T", "Test", "en", null, 1));
        await Refused(ErrorCodes.TooLarge, ItemKinds.Song, CentralFactory.Song("x", new string('a', SyncProtocol.MaxPayloadBytes)));
        await Refused(ErrorCodes.BadRequest, "other", CentralFactory.Song("x"));

        // References of a service need not exist; a theme loses its local id and path.
        var service = new ServicePayload
        {
            Name = "Morning",
            Date = new DateOnly(2027, 1, 3),
            Entries = [new ServiceEntry { Kind = ServiceEntryKind.Song, SongId = Guid.NewGuid() }],
        };
        LibraryEntry saved = (await store.UpsertAsync(ItemKinds.Service, null, service, null, "test")).Item!;
        Assert.Equal(CentralJson.ContentHash(ItemKinds.Service, service), saved.ContentHash);
        Assert.Equal(service.Entries[0].SongId, saved.Payload<ServicePayload>()!.Entries[0].SongId);
        var local = new ThemePayload(Pfc.Domain.Theme.Default with { Id = 5, BackgroundImagePath = "/tmp/a.png" });
        ThemePayload stored = (await store.UpsertAsync(ItemKinds.Theme, null, local, null, "test")).Item!.Payload<ThemePayload>()!;
        Assert.Equal((0L, null), (stored.Theme.Id, stored.Theme.BackgroundImagePath));

        await Assert.ThrowsAsync<CentralException>(() => store.UpsertAsync(ItemKinds.Song, saved.Id, CentralFactory.Song("x"), null, "test"));
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Unused_files_are_removed(string provider)
    {
        await using var server = new CentralFactory(provider);
        LibraryStore store = Store(server);
        BlobStore blobs = server.Get<BlobStore>();
        string shared = await server.StoreBlobAsync([1]);
        string other = await server.StoreBlobAsync([2]);
        var media = new MediaPayload { FileName = "a.bin" };
        Guid first = (await store.UpsertAsync(ItemKinds.Media, null, media, shared, "test")).Item!.Id;
        Guid second = (await store.UpsertAsync(ItemKinds.Media, null, media with { FileName = "b.bin" }, shared, "test")).Item!.Id;

        await store.DeleteAsync(first, "test");
        Assert.NotNull(await blobs.GetAsync(shared));
        await store.UpsertAsync(ItemKinds.Media, second, media, other, "test");
        Assert.Null(await blobs.GetAsync(shared));
        Assert.Throws<FileNotFoundException>(() => blobs.OpenRead(CentralFactory.HashOf([1])).Dispose());
        await store.DeleteAsync(second, "test");
        Assert.Null(await blobs.GetAsync(other));

        // Uploaded but never used: removed by the clean-up of a later start, not at once.
        string orphan = await server.StoreBlobAsync([3]);
        await blobs.DeleteOrphansAsync(TimeSpan.FromDays(1));
        Assert.NotNull(await blobs.GetAsync(orphan));
        server.Clock.Advance(TimeSpan.FromDays(2));
        await blobs.DeleteOrphansAsync(TimeSpan.FromDays(1));
        Assert.Null(await blobs.GetAsync(orphan));
    }

    [Fact]
    public async Task A_restart_keeps_the_server_id_and_the_library()
    {
        string data = Path.Combine(Path.GetTempPath(), "pfc-central-tests", Guid.NewGuid().ToString("N"));
        try
        {
            string serverId;
            await using (var first = new CentralFactory(dataDirectory: data))
            {
                serverId = await Store(first).ServerIdAsync();
                await Store(first).UpsertAsync(ItemKinds.Song, null, CentralFactory.Song("Kept"), null, "test");
            }

            await using var second = new CentralFactory(dataDirectory: data);
            Assert.Equal(serverId, await Store(second).ServerIdAsync());
            Assert.Equal(1, await Store(second).LatestRevisionAsync());
            Assert.True(File.Exists(Path.Combine(data, "central.db")));
            Assert.True(Directory.Exists(Path.Combine(data, "keys")));
        }
        finally
        {
            Directory.Delete(data, recursive: true);
        }
    }
}
