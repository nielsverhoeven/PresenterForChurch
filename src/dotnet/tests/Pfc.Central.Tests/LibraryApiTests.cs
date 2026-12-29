// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Pfc.Central.Contracts;
using Pfc.Central.Persistence;
using Pfc.Central.Services;
using Pfc.Domain;

namespace Pfc.Central.Tests;

public sealed class LibraryApiTests
{
    private const string Base = LibraryApi.BasePath;

    private const string Zefania = """
        <XMLBIBLE biblename="Invented"><INFORMATION><title>Invented Bible</title><language>ENG</language></INFORMATION>
        <BIBLEBOOK bnumber="43"><CHAPTER cnumber="3"><VERS vnumber="16">Invented verse sixteen.</VERS><VERS vnumber="17">Invented verse seventeen.</VERS></CHAPTER></BIBLEBOOK></XMLBIBLE>
        """;

    public static TheoryData<string> AllProviders => Providers.All;

    private static async Task<(HttpClient Client, UserInfo User, NewApiKey Key)> ClientAsync(
        CentralFactory server, UserRoles roles = UserRoles.Admin, bool canWrite = true, int? days = 30)
    {
        UserInfo user = await server.Get<UserService>().CreateAsync($"{Guid.NewGuid():N}@example.org", "Someone", CentralFactory.AdminPassword, roles, "test");
        NewApiKey key = await server.Get<ApiKeyService>().CreateAsync(user.Id, "Test key", canWrite, days);
        HttpClient client = server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.Key);
        return (client, user, key);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        using (response)
        {
            Assert.True(status == response.StatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            return (await response.Content.ReadFromJsonAsync<T>(CentralJson.Options))!;
        }
    }

    private static async Task<string> ErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        ApiError error = await ReadAsync<ApiError>(response, status);
        Assert.Equal(code, error.Code);
        return error.Message;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, object? body = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, Base + path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: CentralJson.Options);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object body) => SendAsync(client, HttpMethod.Post, path, body);

    private static async Task<ApiSong> AddSongAsync(HttpClient client, string title) =>
        await ReadAsync<ApiSong>(await PostAsync(client, "/songs", CentralFactory.Song(title)), HttpStatusCode.Created);

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task A_key_opens_the_api_and_says_what_it_may_do(string provider)
    {
        await using var server = new CentralFactory(provider);
        (HttpClient client, UserInfo user, NewApiKey key) = await ClientAsync(server, UserRoles.ServicePlanner);
        ApiMe me = await ReadAsync<ApiMe>(await client.GetAsync(Base + "/me"));
        Assert.Equal((user.Email, "Test key", false, true), (me.Email, me.KeyName, me.CanWriteLibrary, me.CanWriteServices));
        Assert.Equal(server.Clock.GetUtcNow().AddDays(30), me.KeyExpiresAt);

        Assert.StartsWith("pfc_", key.Key, StringComparison.Ordinal);
        Assert.DoesNotContain(server.Log, line => line.Contains(key.Key, StringComparison.Ordinal));
        Assert.Equal(server.Clock.GetUtcNow(), Assert.Single(await server.Get<ApiKeyService>().ListAsync(user.Id)).LastUsedAt);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task A_key_stops_when_it_ends_is_revoked_or_the_account_closes(string provider)
    {
        await using var server = new CentralFactory(provider);
        UserService users = server.Get<UserService>();
        ApiKeyService keys = server.Get<ApiKeyService>();

        using (HttpClient none = server.CreateClient())
        {
            using HttpResponseMessage answer = await none.GetAsync(Base + "/me");
            Assert.Equal("Bearer", answer.Headers.WwwAuthenticate.ToString());
            Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode);
        }

        (HttpClient ended, _, _) = await ClientAsync(server, days: 1);
        (HttpClient endless, UserInfo owner, NewApiKey endlessKey) = await ClientAsync(server, days: null);
        server.Clock.Advance(TimeSpan.FromDays(1));
        await ErrorAsync(await ended.GetAsync(Base + "/me"), HttpStatusCode.Unauthorized, ErrorCodes.Unauthorized);
        await ReadAsync<ApiMe>(await endless.GetAsync(Base + "/me"));

        // Someone else cannot revoke it; the owner can.
        await Assert.ThrowsAsync<CentralException>(() => keys.RevokeAsync(endlessKey.Info.Id, Guid.NewGuid(), "test"));
        await keys.RevokeAsync(endlessKey.Info.Id, owner.Id, "test");
        await ErrorAsync(await endless.GetAsync(Base + "/me"), HttpStatusCode.Unauthorized, ErrorCodes.Unauthorized);

        (HttpClient client, UserInfo user, _) = await ClientAsync(server);
        await users.UpdateAsync(user.Id, "Someone", UserRoles.Admin, disabled: true, "test");
        await ErrorAsync(await client.GetAsync(Base + "/songs"), HttpStatusCode.Unauthorized, ErrorCodes.Unauthorized);
        await users.UpdateAsync(user.Id, "Someone", UserRoles.None, disabled: false, "test");
        await ErrorAsync(await client.GetAsync(Base + "/songs"), HttpStatusCode.Forbidden, ErrorCodes.Forbidden);
        await users.DeleteAsync(user.Id, "test");
        await ErrorAsync(await client.GetAsync(Base + "/songs"), HttpStatusCode.Unauthorized, ErrorCodes.Unauthorized);
        Assert.Empty(await keys.ListAsync(user.Id));
    }

    [Fact]
    public async Task Keys_and_device_tokens_do_not_open_each_others_api()
    {
        await using var server = new CentralFactory();
        (HttpClient key, _, _) = await ClientAsync(server);
        (HttpClient device, _) = await server.DeviceAsync();
        using HttpResponseMessage sync = await key.GetAsync(SyncProtocol.BasePath + "/info");
        Assert.Equal(HttpStatusCode.Unauthorized, sync.StatusCode);
        await ErrorAsync(await device.GetAsync(Base + "/songs"), HttpStatusCode.Unauthorized, ErrorCodes.Unauthorized);

        // The cookie of a browser does not count either, so no other site can use it.
        HttpClient browser = server.Browser();
        using HttpResponseMessage signedIn = await CentralFactory.SignInAsync(browser);
        await ErrorAsync(await browser.GetAsync(Base + "/songs"), HttpStatusCode.Unauthorized, ErrorCodes.Unauthorized);

        // And a key does not open pages or files of the browser.
        HttpClient noRedirects = server.Browser();
        noRedirects.DefaultRequestHeaders.Authorization = key.DefaultRequestHeaders.Authorization;
        using HttpResponseMessage users = await noRedirects.GetAsync("/users");
        Assert.Equal(HttpStatusCode.Redirect, users.StatusCode);
    }

    [Theory]
    [InlineData(UserRoles.Viewer, true, false, false)]
    [InlineData(UserRoles.LibraryEditor, true, true, false)]
    [InlineData(UserRoles.ServicePlanner, true, false, true)]
    [InlineData(UserRoles.Admin, true, true, true)]
    [InlineData(UserRoles.Admin, false, false, false)]
    public async Task Rights_follow_the_roles_and_the_key(UserRoles roles, bool canWrite, bool library, bool services)
    {
        await using var server = new CentralFactory();
        (HttpClient admin, _, _) = await ClientAsync(server);
        ApiSong song = await AddSongAsync(admin, "Invented song");
        var service = new ServicePayload { Name = "Invented service", Date = new DateOnly(2027, 1, 10) };
        ApiItem<ServicePayload> stored = await ReadAsync<ApiItem<ServicePayload>>(await PostAsync(admin, "/services", service), HttpStatusCode.Created);

        (HttpClient client, _, _) = await ClientAsync(server, roles, canWrite);
        async Task Check(bool allowed, HttpMethod method, string path, object? body)
        {
            using HttpResponseMessage response = await SendAsync(client, method, path, body, "*");
            Assert.True(allowed != (response.StatusCode == HttpStatusCode.Forbidden), $"{method} {path}: {response.StatusCode}");
        }

        await ReadAsync<ApiPage<ApiSongSummary>>(await client.GetAsync(Base + "/songs"));
        await Check(library, HttpMethod.Post, "/songs", CentralFactory.Song("Another"));
        await Check(library, HttpMethod.Put, $"/songs/{song.Id}", CentralFactory.Song("Changed"));
        await Check(library, HttpMethod.Post, "/themes", new ThemePayload(new Theme { Name = "Invented" }));
        await Check(library, HttpMethod.Post, "/media?fileName=a.txt", CentralFactory.Song("x"));
        await Check(library, HttpMethod.Post, "/bibles?translationId=X", CentralFactory.Song("x"));
        await Check(library, HttpMethod.Delete, $"/songs/{song.Id}", null);
        await Check(services, HttpMethod.Post, "/services", service);
        await Check(services, HttpMethod.Put, $"/services/{stored.Id}", service);
        await Check(services, HttpMethod.Post, $"/services/{stored.Id}/duplicate", new ApiDuplicate());
        await Check(services, HttpMethod.Delete, $"/services/{stored.Id}", null);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task A_song_can_be_added_found_changed_and_deleted(string provider)
    {
        await using var server = new CentralFactory(provider);
        (HttpClient client, UserInfo user, _) = await ClientAsync(server);
        SongPayload content = CentralFactory.Song("Één verzonnen lied", "First line", "Second line") with { Songbook = "Invented", SongbookNumber = 12 };
        HttpResponseMessage created = await PostAsync(client, "/songs", content);
        string location = created.Headers.Location!.OriginalString;
        ApiSong song = await ReadAsync<ApiSong>(created, HttpStatusCode.Created);
        Assert.Equal($"{Base}/songs/{song.Id}", location);
        Assert.Equal(["V1"], song.SectionLabels);
        Assert.Equal($"{user.Email} (API: Test key)", song.UpdatedBy);

        ApiPage<ApiSongSummary> found = await ReadAsync<ApiPage<ApiSongSummary>>(await client.GetAsync(Base + "/songs?search=invented 12&pageSize=5"));
        Assert.Equal((1, 5, 1, "First line"), (found.Page, found.PageSize, found.Total, found.Items[0].FirstLine));

        using (HttpResponseMessage one = await client.GetAsync(location))
        {
            Assert.Equal($"\"{song.Revision}\"", one.Headers.ETag!.Tag);
        }

        SongPayload changed = content with { Title = "Changed" };
        await ErrorAsync(await SendAsync(client, HttpMethod.Put, $"/songs/{song.Id}", changed), (HttpStatusCode)428, ErrorCodes.RevisionRequired);
        ApiSong second = await ReadAsync<ApiSong>(await SendAsync(client, HttpMethod.Put, $"/songs/{song.Id}", changed, $"\"{song.Revision}\""));
        Assert.True(second.Revision > song.Revision);
        await ErrorAsync(await SendAsync(client, HttpMethod.Put, $"/songs/{song.Id}", content, $"\"{song.Revision}\""), HttpStatusCode.PreconditionFailed, ErrorCodes.Conflict);
        await ErrorAsync(await SendAsync(client, HttpMethod.Delete, $"/songs/{song.Id}", null, $"\"{song.Revision}\""), HttpStatusCode.PreconditionFailed, ErrorCodes.Conflict);
        await ErrorAsync(await client.GetAsync($"{Base}/themes/{song.Id}"), HttpStatusCode.NotFound, ErrorCodes.NotFound);

        using (HttpResponseMessage gone = await SendAsync(client, HttpMethod.Delete, $"/songs/{song.Id}", null, $"\"{second.Revision}\""))
        {
            Assert.Equal(HttpStatusCode.NoContent, gone.StatusCode);
        }

        await ErrorAsync(await client.GetAsync(location), HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await ErrorAsync(await SendAsync(client, HttpMethod.Put, $"/songs/{song.Id}", content, "*"), HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task Content_that_does_not_fit_is_refused_with_a_reason()
    {
        await using var server = new CentralFactory();
        (HttpClient client, _, _) = await ClientAsync(server);
        SongPayload song = CentralFactory.Song("Song");
        async Task<string> Refused(string path, object body) =>
            await ErrorAsync(await PostAsync(client, path, body), HttpStatusCode.BadRequest, ErrorCodes.InvalidPayload);

        Assert.Contains("V9", await Refused("/songs", song with { Arrangements = [new Arrangement("Short", ["V1", "V9"])] }), StringComparison.Ordinal);
        Assert.Contains("label V1", await Refused("/songs", song with { Sections = [song.Sections[0], song.Sections[0]] }), StringComparison.Ordinal);
        await Refused("/songs", song with { DefaultArrangement = "None" });
        await Refused("/songs", new { title = " " });
        await Refused("/themes", new ThemePayload(new Theme { Name = "T" }, Guid.NewGuid()));

        ServicePayload With(ServiceEntry entry) => new() { Name = "S", Date = new DateOnly(2027, 1, 10), Entries = [entry] };
        await Refused("/services", new { name = "No date" });
        Assert.Contains("Entry 1", await Refused("/services", With(new ServiceEntry { Kind = ServiceEntryKind.Song, SongId = Guid.NewGuid() })), StringComparison.Ordinal);
        await Refused("/services", With(new ServiceEntry { Kind = ServiceEntryKind.Bible, TranslationId = "X", Reference = "nothing" }));
        await Refused("/services", With(new ServiceEntry { Kind = ServiceEntryKind.Text }));
        await Refused("/services", With(new ServiceEntry { Kind = ServiceEntryKind.Media }));

        using var bad = new StringContent("{", Encoding.UTF8, "application/json");
        await ErrorAsync(await client.PostAsync(Base + "/songs", bad), HttpStatusCode.BadRequest, ErrorCodes.BadRequest);
        await ErrorAsync(await client.GetAsync(Base + "/songs?pageSize=201"), HttpStatusCode.BadRequest, ErrorCodes.BadRequest);
        await ErrorAsync(await client.GetAsync(Base + "/services?status=x"), HttpStatusCode.BadRequest, ErrorCodes.BadRequest);
        await ErrorAsync(await client.GetAsync(Base + "/nothing"), HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await ErrorAsync(await client.GetAsync(Base + "/songs/not-an-id"), HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await ErrorAsync(await client.GetAsync(Base + "/services?from=yesterday"), HttpStatusCode.BadRequest, ErrorCodes.BadRequest);
        await ErrorAsync(await client.GetAsync(Base + "/songs?page=x"), HttpStatusCode.BadRequest, ErrorCodes.BadRequest);
        await ErrorAsync(await client.PostAsync(Base + "/media", null), HttpStatusCode.BadRequest, ErrorCodes.BadRequest);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task A_service_is_built_checked_copied_and_guards_its_songs(string provider)
    {
        await using var server = new CentralFactory(provider);
        (HttpClient client, _, _) = await ClientAsync(server);
        ApiSong song = await AddSongAsync(client, "Invented song");
        using (var xml = new StringContent(Zefania, Encoding.UTF8, "application/xml"))
        {
            ApiFileItem<BiblePayload> bible = await ReadAsync<ApiFileItem<BiblePayload>>(await client.PostAsync(Base + "/bibles?translationId=INV", xml), HttpStatusCode.Created);
            Assert.Equal(("Invented Bible", "en", 2), (bible.Content.Name, bible.Content.Language, bible.Content.VerseCount));
        }

        ApiPassage passage = await ReadAsync<ApiPassage>(await client.GetAsync(Base + "/bibles/inv/passage?reference=Joh 3:16"));
        Assert.Equal(("John 3:16", "Invented verse sixteen."), (passage.Reference, Assert.Single(passage.Verses).Text));
        await ErrorAsync(await client.GetAsync(Base + "/bibles/inv/passage?reference=Gen 1"), HttpStatusCode.NotFound, ErrorCodes.NotFound);

        var service = new ServicePayload
        {
            Name = "Morning",
            Date = new DateOnly(2027, 1, 10),
            StartTime = new TimeOnly(10, 0),
            Entries =
            [
                new ServiceEntry { Kind = ServiceEntryKind.Song, SongId = song.Id },
                new ServiceEntry { Kind = ServiceEntryKind.Bible, TranslationId = "INV", Reference = "Joh. 3:16-17" },
                new ServiceEntry { Kind = ServiceEntryKind.Text, Title = "Welcome", Slides = ["Good morning"] },
            ],
        };
        ApiItem<ServicePayload> stored = await ReadAsync<ApiItem<ServicePayload>>(await PostAsync(client, "/services", service), HttpStatusCode.Created);
        Assert.Equal("John 3:16-17", stored.Content.Entries[1].Reference);

        ApiServiceCheck check = await ReadAsync<ApiServiceCheck>(await client.GetAsync($"{Base}/services/{stored.Id}/check"));
        Assert.Equal("warning", Assert.Single(check.Issues).Severity);
        Assert.Equal("Invented song", check.Titles[stored.Content.Entries[0].Id]);

        ApiItem<ServicePayload> copy = await ReadAsync<ApiItem<ServicePayload>>(
            await PostAsync(client, $"/services/{stored.Id}/duplicate", new ApiDuplicate(new DateOnly(2027, 2, 7), "Copy")), HttpStatusCode.Created);
        Assert.Equal(("Copy", new DateOnly(2027, 2, 7), 3), (copy.Content.Name, copy.Content.Date, copy.Content.Entries.Count));
        using (HttpResponseMessage bare = await client.PostAsync($"{Base}/services/{stored.Id}/duplicate", null))
        {
            Assert.Equal(HttpStatusCode.Created, bare.StatusCode);
        }

        ApiPage<ApiServiceSummary> february = await ReadAsync<ApiPage<ApiServiceSummary>>(await client.GetAsync(Base + "/services?from=2027-02-01&to=2027-02-28&status=draft"));
        Assert.Equal(copy.Id, Assert.Single(february.Items).Id);

        string message = await ErrorAsync(await SendAsync(client, HttpMethod.Delete, $"/songs/{song.Id}", null, "*"), HttpStatusCode.Conflict, ErrorCodes.InUse);
        Assert.Contains("Morning", message, StringComparison.Ordinal);
        using (HttpResponseMessage forced = await SendAsync(client, HttpMethod.Delete, $"/songs/{song.Id}?force=true", null, "*"))
        {
            Assert.Equal(HttpStatusCode.NoContent, forced.StatusCode);
        }

        // The gap that is there now does not stop other changes of the service.
        ApiItem<ServicePayload> renamed = await ReadAsync<ApiItem<ServicePayload>>(
            await SendAsync(client, HttpMethod.Put, $"/services/{stored.Id}", stored.Content with { Name = "Renamed" }, $"\"{stored.Revision}\""));
        Assert.Equal("Renamed", renamed.Content.Name);
    }

    [Fact]
    public async Task What_was_wrong_already_does_not_stop_another_change()
    {
        await using var server = new CentralFactory();
        (HttpClient client, _, _) = await ClientAsync(server);
        LibraryStore store = server.Get<LibraryStore>();
        SongPayload content = CentralFactory.Song("Song") with { Arrangements = [new Arrangement("Old", ["V1", "V7"])] };
        Guid songId = (await store.UpsertAsync(ItemKinds.Song, null, content, null, "test")).Item!.Id;
        string path = $"/songs/{songId}";
        ApiSong song = await ReadAsync<ApiSong>(await SendAsync(client, HttpMethod.Put, path, content with { Title = "Other" }, "W/\"1\""));
        Assert.Equal("Other", song.Content.Title);
        await ErrorAsync(
            await SendAsync(client, HttpMethod.Put, path, content with { Arrangements = [new Arrangement("Old", ["V1", "V8"])] }, "*"), HttpStatusCode.BadRequest, ErrorCodes.InvalidPayload);

        var gap = new ServiceEntry { Kind = ServiceEntryKind.Text };
        var service = new ServicePayload { Name = "Service", Date = new DateOnly(2027, 1, 10), Entries = [gap] };
        Guid serviceId = (await store.UpsertAsync(ItemKinds.Service, null, service, null, "test")).Item!.Id;
        await ReadAsync<ApiItem<ServicePayload>>(await SendAsync(client, HttpMethod.Put, $"/services/{serviceId}", service with { StartTime = new TimeOnly(9, 30) }, "*"));
    }

    [Fact]
    public async Task A_mistyped_name_is_refused_and_lines_are_tidied()
    {
        await using var server = new CentralFactory();
        (HttpClient client, _, _) = await ClientAsync(server);
        ApiSong song = await AddSongAsync(client, "Song");
        string message = await ErrorAsync(
            await SendAsync(client, HttpMethod.Put, $"/songs/{song.Id}", new { title = "x", section = Array.Empty<string>() }, "*"), HttpStatusCode.BadRequest, ErrorCodes.BadRequest);
        Assert.Contains("section", message, StringComparison.Ordinal);
        ApiSong untidy = await ReadAsync<ApiSong>(await PostAsync(client, "/songs", CentralFactory.Song("Untidy", " ", "One  ", "two\nthree", "")), HttpStatusCode.Created);
        Assert.Equal(["One", "two", "three"], untidy.Content.Sections[0].Lines);
    }

    [Fact]
    public async Task A_picture_in_a_block_of_a_theme_must_exist_and_stays_while_it_is_used()
    {
        await using var server = new CentralFactory();
        (HttpClient client, _, _) = await ClientAsync(server);
        using var file = new ByteArrayContent(PhotoTests.Jpeg());
        ApiFileItem<MediaPayload> media = await ReadAsync<ApiFileItem<MediaPayload>>(
            await client.PostAsync(new Uri("/api/v1/media?fileName=logo.jpg", UriKind.Relative), file), HttpStatusCode.Created);
        ThemePayload With(Guid picture) => new(Theme.Default with
        {
            Name = "Logo",
            Blocks = [ThemeTemplates.NewBlock(ThemeBlockContent.Picture) with { MediaId = picture }],
        });

        await ErrorAsync(await PostAsync(client, "/themes", With(Guid.NewGuid())), HttpStatusCode.BadRequest, ErrorCodes.InvalidPayload);
        await ReadAsync<ApiItem<ThemePayload>>(await PostAsync(client, "/themes", With(media.Id)), HttpStatusCode.Created);
        string message = await ErrorAsync(await SendAsync(client, HttpMethod.Delete, $"/media/{media.Id}", null, "*"), HttpStatusCode.Conflict, ErrorCodes.InUse);
        Assert.Contains("Logo", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Media_goes_up_and_down()
    {
        await using var server = new CentralFactory();
        (HttpClient client, _, _) = await ClientAsync(server);
        byte[] bytes = Encoding.UTF8.GetBytes("<html>invented</html>");
        using var body = new ByteArrayContent(bytes);
        ApiFileItem<MediaPayload> item = await ReadAsync<ApiFileItem<MediaPayload>>(
            await client.PostAsync(Base + "/media?fileName=..%2Fpage.html&tags=one,two", body), HttpStatusCode.Created);
        Assert.Equal(("page.html", "other", bytes.LongLength), (item.Content.FileName, item.Content.MediaType, item.File!.Size));
        Assert.Equal(["one", "two"], item.Content.Tags);

        using (HttpResponseMessage file = await client.GetAsync($"{Base}/media/{item.Id}/file"))
        {
            Assert.Equal(bytes, await file.Content.ReadAsByteArrayAsync());
            Assert.Equal("attachment", file.Content.Headers.ContentDisposition!.DispositionType);
        }

        ApiFileItem<MediaPayload> renamed = await ReadAsync<ApiFileItem<MediaPayload>>(
            await SendAsync(client, HttpMethod.Put, $"/media/{item.Id}", new ApiMediaChange("other", []), "*"));
        Assert.Equal("other.html", renamed.Content.FileName);

        using var empty = new ByteArrayContent([]);
        await ErrorAsync(await client.PostAsync(Base + "/media?fileName=a.png", empty), HttpStatusCode.BadRequest, ErrorCodes.BadRequest);
        using var notBible = new StringContent("<x/>");
        await ErrorAsync(await client.PostAsync(Base + "/bibles?translationId=X", notBible), HttpStatusCode.BadRequest, ErrorCodes.InvalidPayload);
    }

    [Fact]
    public async Task The_description_covers_the_library_api_only()
    {
        await using var server = new CentralFactory();
        using JsonDocument document = JsonDocument.Parse(await server.CreateClient().GetStringAsync(Base + "/openapi.json"));
        string[] paths = [.. document.RootElement.GetProperty("paths").EnumerateObject().Select(p => p.Name)];
        Assert.Contains(Base + "/songs/{id}", paths);
        Assert.Contains(Base + "/services/{id}/duplicate", paths);
        Assert.All(paths, p => Assert.StartsWith(Base + "/", p, StringComparison.Ordinal));
        Assert.True(document.RootElement.GetProperty("components").GetProperty("schemas").TryGetProperty("ServicePayload", out _));
        JsonElement upload = document.RootElement.GetProperty("paths").GetProperty(Base + "/media").GetProperty("post").GetProperty("requestBody").GetProperty("content");
        Assert.Equal("application/octet-stream", Assert.Single(upload.EnumerateObject()).Name);
    }

    [Fact]
    public async Task Plain_http_from_elsewhere_is_refused()
    {
        await using var server = new CentralFactory(
            settings: new() { ["Central:AllowInsecureHttp"] = "false" }, environment: "Production", filter: new RemoteAddress(IPAddress.Parse("192.0.2.10")));
        await ErrorAsync(await server.CreateClient().GetAsync(Base + "/songs"), HttpStatusCode.BadRequest, ErrorCodes.HttpsRequired);
    }
}
