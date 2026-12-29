// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Pfc.Central.Contracts;
using Pfc.Central.Persistence;
using Pfc.Central.Services;

namespace Pfc.Central.Tests;

public sealed class SyncApiTests
{
    private const string Base = SyncProtocol.BasePath;

    public static TheoryData<string> AllProviders => Providers.All;

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        Assert.Equal(status, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>(CentralJson.Options))!;
    }

    private static async Task ErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        using (response)
        {
            Assert.Equal(code, (await ReadAsync<ApiError>(response, status)).Code);
        }
    }

    private static Task<ChangesResponse> ChangesAsync(HttpClient client, string query = "") =>
        client.GetFromJsonAsync<ChangesResponse>(Base + "/changes" + query, CentralJson.Options)!;

    private static async Task<Guid> AddSongAsync(CentralFactory server, string title, Guid? id = null)
    {
        UpsertResult result = await server.Get<LibraryStore>().UpsertAsync(ItemKinds.Song, id, CentralFactory.Song(title), null, "test");
        return result.Item!.Id;
    }

    private static PushItem Push(Guid id, long baseRevision, SongPayload song) =>
        new(id, ItemKinds.Song, baseRevision, false, CentralJson.ToElement(song));

    private static async Task<PushResponse> PushAsync(HttpClient client, params PushItem[] items)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(Base + "/items", new PushRequest(items), CentralJson.Options);
        return await ReadAsync<PushResponse>(response);
    }

    private static async Task<HttpResponseMessage> PutAsync(HttpClient client, string hash, byte[] content, bool chunked = false)
    {
        using HttpContent body = chunked ? new StreamContent(new NonSeekableStream(content)) : new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        return await client.PutAsync($"{Base}/blobs/{hash}", body);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Enrol_gives_a_token_that_opens_info(string provider)
    {
        await using var server = new CentralFactory(provider);
        (HttpClient client, EnrolResponse device) = await server.DeviceAsync(canWrite: false);

        Assert.False(device.CanWrite);
        Assert.Equal("Presenter for Church Central", device.ServerName);
        Assert.Equal(43, device.Token.Length);
        ServerInfo info = (await client.GetFromJsonAsync<ServerInfo>(Base + "/info", CentralJson.Options))!;
        Assert.Equal((device.ServerId, SyncProtocol.Version, 0L, false), (info.ServerId, info.Protocol, info.LatestRevision, info.CanWrite));
        Assert.Equal(200L * 1024 * 1024, info.MaxBlobBytes);
        Assert.DoesNotContain(server.Log, line => line.Contains(device.Token, StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Enrol_refuses_wrong_reused_and_expired_codes(string provider)
    {
        await using var server = new CentralFactory(provider);
        DeviceService devices = server.Get<DeviceService>();
        HttpClient client = server.CreateClient();
        Task<HttpResponseMessage> Enrol(string code) => client.PostAsJsonAsync(Base + "/enrol", new EnrolRequest(code, "Computer"), CentralJson.Options);

        await ErrorAsync(await Enrol("AAAA-BBBB-CCCC"), HttpStatusCode.Unauthorized, ErrorCodes.InvalidCode);

        NewEnrolmentCode code = await devices.CreateEnrolmentCodeAsync(true, "test");
        Assert.Matches("^[2-9A-HJ-NP-Z]{4}-[2-9A-HJ-NP-Z]{4}-[2-9A-HJ-NP-Z]{4}$", code.Code);

        // Typed without dashes and in lower case.
        using (HttpResponseMessage first = await Enrol(code.Code.Replace("-", " ", StringComparison.Ordinal).ToLowerInvariant()))
        {
            Assert.True((await ReadAsync<EnrolResponse>(first)).CanWrite);
        }

        await ErrorAsync(await Enrol(code.Code), HttpStatusCode.Unauthorized, ErrorCodes.InvalidCode);

        NewEnrolmentCode late = await devices.CreateEnrolmentCodeAsync(true, "test");
        server.Clock.Advance(SyncProtocol.EnrolmentCodeLifetime);
        await ErrorAsync(await Enrol(late.Code), HttpStatusCode.Unauthorized, ErrorCodes.InvalidCode);
    }

    [Fact]
    public async Task Enrol_is_rate_limited_and_refuses_bad_bodies()
    {
        await using var server = new CentralFactory();
        HttpClient client = server.CreateClient();
        using (var bad = new StringContent("{", Encoding.UTF8, "application/json"))
        {
            await ErrorAsync(await client.PostAsync(Base + "/enrol", bad), HttpStatusCode.BadRequest, ErrorCodes.BadRequest);
        }

        for (int i = 0; i < 9; i++)
        {
            using HttpResponseMessage r = await client.PostAsJsonAsync(Base + "/enrol", new EnrolRequest("AAAA", "Computer"), CentralJson.Options);
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        }

        await ErrorAsync(
            await client.PostAsJsonAsync(Base + "/enrol", new EnrolRequest("AAAA", "Computer"), CentralJson.Options),
            HttpStatusCode.TooManyRequests, ErrorCodes.RateLimited);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Missing_wrong_or_revoked_token_is_unauthorized(string provider)
    {
        await using var server = new CentralFactory(provider);
        HttpClient anonymous = server.CreateClient();
        await ErrorAsync(await anonymous.GetAsync(Base + "/info"), HttpStatusCode.Unauthorized, ErrorCodes.Unauthorized);
        await ErrorAsync(await anonymous.GetAsync(Base + "/changes"), HttpStatusCode.Unauthorized, ErrorCodes.Unauthorized);
        anonymous.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "not-a-token");
        await ErrorAsync(await anonymous.GetAsync(Base + "/info"), HttpStatusCode.Unauthorized, ErrorCodes.Unauthorized);

        (HttpClient client, EnrolResponse device) = await server.DeviceAsync();
        using (HttpResponseMessage ok = await client.GetAsync(Base + "/info"))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        DeviceService devices = server.Get<DeviceService>();
        await devices.RenameAsync(device.DeviceId, "Front desk", "test");
        DeviceInfo listed = Assert.Single(await devices.ListAsync());
        Assert.Equal(("Front desk", server.Clock.GetUtcNow(), "0.1"), (listed.Name, listed.LastSeenAt!.Value, listed.AppVersion));
        await devices.RevokeAsync(device.DeviceId, "test");
        await ErrorAsync(await client.GetAsync(Base + "/info"), HttpStatusCode.Unauthorized, ErrorCodes.Unauthorized);
    }

    [Fact]
    public async Task A_signed_in_browser_cannot_use_the_sync_api()
    {
        await using var server = new CentralFactory();
        HttpClient browser = server.Browser();
        using HttpResponseMessage signedIn = await CentralFactory.SignInAsync(browser);
        await ErrorAsync(await browser.GetAsync(Base + "/changes"), HttpStatusCode.Unauthorized, ErrorCodes.Unauthorized);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Changes_pages_with_a_cursor(string provider)
    {
        await using var server = new CentralFactory(provider);
        (HttpClient client, EnrolResponse device) = await server.DeviceAsync();
        var ids = new List<Guid>();
        for (int i = 1; i <= 5; i++)
        {
            ids.Add(await AddSongAsync(server, $"Song {i}"));
        }

        ChangesResponse first = await ChangesAsync(client, "?limit=2");
        Assert.Equal((2L, true, 5L, device.ServerId), (first.NextCursor, first.HasMore, first.LatestRevision, first.ServerId));
        ChangesResponse second = await ChangesAsync(client, $"?since={first.NextCursor}&limit=2");
        ChangesResponse third = await ChangesAsync(client, $"?since={second.NextCursor}&limit=2");
        Assert.Equal((5L, false), (third.NextCursor, third.HasMore));
        Assert.Equal(ids, first.Items.Concat(second.Items).Concat(third.Items).Select(i => i.Id));
        ChangesResponse none = await ChangesAsync(client, "?since=5");
        Assert.Empty(none.Items);
        Assert.Equal((5L, false), (none.NextCursor, none.HasMore));

        Assert.False((await ChangesAsync(client, "?limit=5")).HasMore);
        Assert.Equal(5, (await ChangesAsync(client, "?limit=100000")).Items.Count);
        await ErrorAsync(await client.GetAsync(Base + "/changes?since=abc"), HttpStatusCode.BadRequest, ErrorCodes.BadRequest);
        await ErrorAsync(await client.GetAsync(Base + "/changes?limit=0"), HttpStatusCode.BadRequest, ErrorCodes.BadRequest);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Changes_gives_each_item_once_as_it_is_now_with_tombstones_and_a_kind_filter(string provider)
    {
        await using var server = new CentralFactory(provider);
        LibraryStore store = server.Get<LibraryStore>();
        (HttpClient client, _) = await server.DeviceAsync();
        Guid song = await AddSongAsync(server, "First title");
        Guid gone = await AddSongAsync(server, "To be removed");
        string hash = await server.StoreBlobAsync([1, 2, 3], "image/png");
        Guid media = (await store.UpsertAsync(ItemKinds.Media, null, new MediaPayload { FileName = "background.png", MediaType = "image" }, hash, "test")).Item!.Id;
        await store.UpsertAsync(ItemKinds.Theme, null, ThemePayload.From(Pfc.Domain.Theme.Default, media), null, "test");
        await AddSongAsync(server, "Second title", song);
        await store.DeleteAsync(gone, "test");

        ChangesResponse all = await ChangesAsync(client);
        Assert.Equal([ItemKinds.Media, ItemKinds.Theme, ItemKinds.Song, ItemKinds.Song], all.Items.Select(i => i.Kind));
        Assert.Equal([3L, 4, 5, 6], all.Items.Select(i => i.Revision));
        SyncItem changed = all.Items.Single(i => i.Id == song);
        Assert.Equal("Second title", CentralJson.Read<SongPayload>(changed.Payload)!.Title);
        SyncItem tombstone = all.Items.Single(i => i.Id == gone);
        Assert.True(tombstone.Deleted);
        Assert.Null(tombstone.Payload);
        Assert.Null(tombstone.Blob);
        Assert.Equal("To be removed", tombstone.Name);
        Assert.Equal(new BlobRef(hash, 3, "image/png"), all.Items[0].Blob);

        ChangesResponse songs = await ChangesAsync(client, "?kinds=song&limit=1");
        Assert.True(songs.HasMore);
        Assert.Equal(song, Assert.Single(songs.Items).Id);
        Assert.Equal([ItemKinds.Media, ItemKinds.Theme], (await ChangesAsync(client, "?kinds=theme,media,unknown")).Items.Select(i => i.Kind));
        Assert.Empty((await ChangesAsync(client, "?kinds=unknown")).Items);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Push_accepts_reports_unchanged_and_conflict(string provider)
    {
        await using var server = new CentralFactory(provider);
        (HttpClient client, _) = await server.DeviceAsync();
        var id = Guid.NewGuid();

        PushResult created = Assert.Single((await PushAsync(client, Push(id, 0, CentralFactory.Song("From a device")))).Results);
        Assert.Equal((PushStatus.Accepted, 1L), (created.Status, created.Revision));

        PushResponse again = await PushAsync(client, Push(id, 0, CentralFactory.Song("From a device")));
        Assert.Equal((PushStatus.Unchanged, 1L, 1L), (again.Results[0].Status, again.Results[0].Revision, again.LatestRevision));

        PushResult updated = (await PushAsync(client, Push(id, 1, CentralFactory.Song("Changed on the device")))).Results[0];
        Assert.Equal((PushStatus.Accepted, 2L), (updated.Status, updated.Revision));

        PushResult conflict = (await PushAsync(client, Push(id, 1, CentralFactory.Song("Changed from an old copy")))).Results[0];
        Assert.Equal((PushStatus.Conflict, 2L), (conflict.Status, conflict.Revision));
        Assert.Equal("Changed on the device", conflict.Current!.Name);
        Assert.Equal("Changed on the device", CentralJson.Read<SongPayload>(conflict.Current.Payload)!.Title);
        Assert.Equal("device:Test computer", (await server.Get<LibraryStore>().GetAsync(id))!.UpdatedBy);

        // A deletion on the server is a conflict for an old copy.
        await server.Get<LibraryStore>().DeleteAsync(id, "test");
        PushResult deleted = (await PushAsync(client, Push(id, 2, CentralFactory.Song("Changed after the delete")))).Results[0];
        Assert.Equal(PushStatus.Conflict, deleted.Status);
        Assert.True(deleted.Current!.Deleted);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Push_rejects_bad_items_one_by_one(string provider)
    {
        await using var server = new CentralFactory(provider);
        (HttpClient client, _) = await server.DeviceAsync();
        JsonElement song = CentralJson.ToElement(CentralFactory.Song("Good"));
        var media = new MediaPayload { FileName = "loop.mp4", MediaType = "video" };
        PushItem[] items =
        [
            new(Guid.NewGuid(), ItemKinds.Service, 0, false, CentralJson.ToElement(new ServicePayload { Name = "Morning" })),
            new(Guid.NewGuid(), ItemKinds.Song, 0, true, null),
            new(Guid.NewGuid(), ItemKinds.Song, 0, false, CentralJson.ToElement(new SongPayload())),
            new(Guid.NewGuid(), ItemKinds.Song, 0, false, null),
            new(Guid.NewGuid(), ItemKinds.Media, 0, false, CentralJson.ToElement(media), CentralFactory.HashOf([9])),
            new(Guid.NewGuid(), ItemKinds.Media, 0, false, CentralJson.ToElement(media with { FileName = "../loop.mp4" })),
            new(Guid.NewGuid(), ItemKinds.Song, 7, false, song),
            new(Guid.NewGuid(), ItemKinds.Song, 0, false, song),
        ];

        PushResponse response = await PushAsync(client, items);

        Assert.Equal(items.Select(i => i.Id), response.Results.Select(r => r.Id));
        Assert.Equal(
            [
                ErrorCodes.KindNotAllowed, ErrorCodes.DeleteNotAllowed, ErrorCodes.InvalidPayload, ErrorCodes.InvalidPayload,
                ErrorCodes.BlobMissing, ErrorCodes.InvalidPayload, ErrorCodes.NotFound, null,
            ],
            response.Results.Select(r => r.Code));
        Assert.Equal(PushStatus.Accepted, response.Results[^1].Status);
        Assert.Equal(1, response.LatestRevision);

        // An item that cannot even be read does not fail the request.
        using var raw = new StringContent(
            $$"""{"items":[{"id":"{{Guid.NewGuid()}}","kind":"song","baseRevision":"x"},null]}""", Encoding.UTF8, "application/json");
        using HttpResponseMessage unreadable = await client.PostAsync(Base + "/items", raw);
        Assert.All((await ReadAsync<PushResponse>(unreadable)).Results, r => Assert.Equal(PushStatus.Rejected, r.Status));
    }

    [Fact]
    public async Task Push_limits_the_number_of_items_and_needs_write_permission()
    {
        await using var server = new CentralFactory();
        (HttpClient writer, _) = await server.DeviceAsync();
        PushItem[] many = [.. Enumerable.Range(0, SyncProtocol.MaxPushItems + 1).Select(i => Push(Guid.NewGuid(), 0, CentralFactory.Song($"S{i}")))];
        await ErrorAsync(
            await writer.PostAsJsonAsync(Base + "/items", new PushRequest(many), CentralJson.Options),
            HttpStatusCode.RequestEntityTooLarge, ErrorCodes.TooLarge);
        using (var none = new StringContent("{}", Encoding.UTF8, "application/json"))
        {
            await ErrorAsync(await writer.PostAsync(Base + "/items", none), HttpStatusCode.BadRequest, ErrorCodes.BadRequest);
        }

        (HttpClient reader, _) = await server.DeviceAsync(canWrite: false, name: "Reader");
        await ErrorAsync(
            await reader.PostAsJsonAsync(Base + "/items", new PushRequest([]), CentralJson.Options),
            HttpStatusCode.Forbidden, ErrorCodes.Forbidden);
        byte[] content = [1];
        await ErrorAsync(await PutAsync(reader, CentralFactory.HashOf(content), content), HttpStatusCode.Forbidden, ErrorCodes.Forbidden);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Blob_upload_checks_hash_and_size_and_is_idempotent(string provider)
    {
        await using var server = new CentralFactory(provider, new() { ["Central:MaxBlobMegabytes"] = "1" });
        (HttpClient client, _) = await server.DeviceAsync();
        byte[] content = Encoding.UTF8.GetBytes("invented file content");
        string hash = CentralFactory.HashOf(content);

        using (HttpResponseMessage created = await PutAsync(client, hash, content))
        {
            Assert.Equal(new BlobRef(hash, content.Length, "image/png"), await ReadAsync<BlobRef>(created, HttpStatusCode.Created));
        }

        using (HttpResponseMessage again = await PutAsync(client, hash, content))
        {
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        }

        Assert.True(File.Exists(Path.Combine(server.DataDirectory, "blobs", hash[..2], hash[2..4], hash)));
        await ErrorAsync(await PutAsync(client, CentralFactory.HashOf([1]), content), HttpStatusCode.BadRequest, ErrorCodes.HashMismatch);
        await ErrorAsync(await PutAsync(client, "xyz", content), HttpStatusCode.BadRequest, ErrorCodes.BadRequest);

        byte[] big = new byte[(1024 * 1024) + 1];
        await ErrorAsync(await PutAsync(client, CentralFactory.HashOf(big), big), HttpStatusCode.RequestEntityTooLarge, ErrorCodes.TooLarge);
        await ErrorAsync(await PutAsync(client, CentralFactory.HashOf(big), big, chunked: true), HttpStatusCode.RequestEntityTooLarge, ErrorCodes.TooLarge);
        Assert.Empty(Directory.GetFiles(Path.Combine(server.DataDirectory, "blobs", "tmp")));
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Blob_download_supports_ranges_and_only_serves_files_in_use(string provider)
    {
        await using var server = new CentralFactory(provider);
        (HttpClient client, _) = await server.DeviceAsync(canWrite: false);
        byte[] content = [.. Enumerable.Range(0, 100).Select(i => (byte)i)];
        string hash = await server.StoreBlobAsync(content, "video/mp4");
        await ErrorAsync(await client.GetAsync($"{Base}/blobs/{hash}"), HttpStatusCode.NotFound, ErrorCodes.NotFound);

        LibraryStore store = server.Get<LibraryStore>();
        LibraryEntry item = (await store.UpsertAsync(ItemKinds.Media, null, new MediaPayload { FileName = "loop.mp4", MediaType = "video" }, hash, "test")).Item!;

        using (HttpResponseMessage whole = await client.GetAsync($"{Base}/blobs/{hash}"))
        {
            Assert.Equal(content, await whole.Content.ReadAsByteArrayAsync());
            Assert.Equal($"\"{hash}\"", whole.Headers.ETag!.Tag);
            Assert.Equal("video/mp4", whole.Content.Headers.ContentType!.MediaType);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Base}/blobs/{hash}");
        request.Headers.Range = new RangeHeaderValue(10, 19);
        using (HttpResponseMessage part = await client.SendAsync(request))
        {
            Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
            Assert.Equal(content[10..20], await part.Content.ReadAsByteArrayAsync());
        }

        await store.DeleteAsync(item.Id, "test");
        await ErrorAsync(await client.GetAsync($"{Base}/blobs/{hash}"), HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await ErrorAsync(await client.GetAsync($"{Base}/blobs/..%2Fcentral.db"), HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task Production_refuses_plain_http_on_the_api()
    {
        await using var server = new CentralFactory(settings: new() { ["Central:AllowInsecureHttp"] = "false" }, environment: "Production");
        HttpClient plain = server.CreateClient(new() { AllowAutoRedirect = false });
        await ErrorAsync(await plain.GetAsync(Base + "/info"), HttpStatusCode.BadRequest, ErrorCodes.HttpsRequired);
        await ErrorAsync(
            await plain.PostAsJsonAsync(Base + "/enrol", new EnrolRequest("AAAA", "Computer"), CentralJson.Options),
            HttpStatusCode.BadRequest, ErrorCodes.HttpsRequired);
        using (HttpResponseMessage health = await plain.GetAsync("/healthz"))
        {
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        }

        HttpClient secure = server.CreateClient(new() { BaseAddress = new Uri("https://central.example.org"), AllowAutoRedirect = false });
        await ErrorAsync(await secure.GetAsync(Base + "/info"), HttpStatusCode.Unauthorized, ErrorCodes.Unauthorized);
        using HttpResponseMessage login = await secure.GetAsync("/login");
        Assert.True(login.Headers.Contains("Strict-Transport-Security"));
        Assert.Contains(login.Headers.GetValues("Set-Cookie"), c => c.Contains("secure", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Loopback_is_exempt_from_https()
    {
        await using var server = new CentralFactory(
            settings: new() { ["Central:AllowInsecureHttp"] = "false" }, environment: "Production", filter: new RemoteAddress(IPAddress.Loopback));
        HttpClient local = server.CreateClient(new() { AllowAutoRedirect = false });
        await ErrorAsync(await local.GetAsync(Base + "/info"), HttpStatusCode.Unauthorized, ErrorCodes.Unauthorized);
        using HttpResponseMessage login = await local.GetAsync("/login");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task Forwarded_proto_counts_as_https_only_when_trusted()
    {
        var settings = new Dictionary<string, string?> { ["Central:AllowInsecureHttp"] = "false", ["Central:TrustForwardedHeaders"] = "true" };
        await using var trusted = new CentralFactory(settings: settings, environment: "Production", filter: new RemoteAddress(IPAddress.Parse("192.0.2.1")));
        HttpClient client = trusted.CreateClient();
        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "192.0.2.7");
        await ErrorAsync(await client.GetAsync(Base + "/info"), HttpStatusCode.Unauthorized, ErrorCodes.Unauthorized);

        settings["Central:TrustForwardedHeaders"] = "false";
        await using var direct = new CentralFactory(settings: settings, environment: "Production");
        HttpClient spoofing = direct.CreateClient();
        spoofing.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        await ErrorAsync(await spoofing.GetAsync(Base + "/info"), HttpStatusCode.BadRequest, ErrorCodes.HttpsRequired);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Healthz_answers_anonymously_with_security_headers(string provider)
    {
        await using var server = new CentralFactory(provider);
        using HttpResponseMessage response = await server.CreateClient().GetAsync("/healthz");

        Assert.Equal("""{"status":"ok"}""", await response.Content.ReadAsStringAsync());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.True(response.Headers.Contains("Referrer-Policy"));
    }

    private sealed class NonSeekableStream(byte[] content) : MemoryStream(content)
    {
        public override bool CanSeek => false;
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task A_theme_with_blocks_cannot_be_flattened_by_an_older_application(string provider)
    {
        await using var server = new CentralFactory(provider);
        (HttpClient client, _) = await server.DeviceAsync();
        var id = Guid.NewGuid();
        Pfc.Domain.Theme theme = Pfc.Domain.ThemeTemplates.For(Pfc.Domain.ThemeKind.Song)[0].Theme;
        PushItem Item(long revision, Pfc.Domain.Theme t) => new(id, ItemKinds.Theme, revision, false, CentralJson.ToElement(ThemePayload.From(t)));
        Assert.Equal(PushStatus.Accepted, (await PushAsync(client, Item(0, theme))).Results[0].Status);

        PushResult old = (await PushAsync(client, Item(1, theme with { Blocks = null, TitleBlocks = null, BackgroundColor = "#101010" }))).Results[0];
        Assert.Equal(PushStatus.Rejected, old.Status);
        Assert.NotNull((await server.Get<LibraryStore>().GetAsync(id))!.Payload<ThemePayload>()!.Theme.Blocks);

        Assert.Equal(PushStatus.Accepted, (await PushAsync(client, Item(1, theme with { BackgroundColor = "#101010" }))).Results[0].Status);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task An_older_application_does_not_take_the_pictures_out_of_the_blocks(string provider)
    {
        await using var server = new CentralFactory(provider);
        (HttpClient client, _) = await server.DeviceAsync();
        var id = Guid.NewGuid();
        Pfc.Domain.ThemeBlock picture = Pfc.Domain.ThemeTemplates.NewBlock(Pfc.Domain.ThemeBlockContent.Picture) with { MediaId = Guid.NewGuid() };
        Pfc.Domain.Theme With(Guid? media, string color) => Pfc.Domain.Theme.Default with { BackgroundColor = color, Blocks = [picture with { MediaId = media }] };
        async Task<Guid?> Push(long revision, Pfc.Domain.Theme theme, bool knows)
        {
            var item = new PushItem(id, ItemKinds.Theme, revision, false, CentralJson.ToElement(ThemePayload.From(theme)));
            using HttpResponseMessage response = await client.PostAsJsonAsync(Base + "/items", new PushRequest([item], knows), CentralJson.Options);
            PushResponse answer = (await response.Content.ReadFromJsonAsync<PushResponse>(CentralJson.Options))!;
            Assert.Equal(PushStatus.Accepted, answer.Results[0].Status);
            return (await server.Get<LibraryStore>().GetAsync(id))!.Payload<ThemePayload>()!.Theme.Blocks![0].MediaId;
        }

        Assert.Equal(picture.MediaId, await Push(0, With(picture.MediaId, "#101010"), knows: true));
        Assert.Equal(picture.MediaId, await Push(1, With(null, "#202020"), knows: false));
        Assert.Null(await Push(2, With(null, "#303030"), knows: true));
    }
}
