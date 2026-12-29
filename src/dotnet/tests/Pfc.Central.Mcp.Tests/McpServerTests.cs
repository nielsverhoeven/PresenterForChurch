// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Pfc.Central.Contracts;
using Pfc.Central.Persistence;
using Pfc.Central.Services;
using Pfc.Central.Tests;

namespace Pfc.Central.Mcp.Tests;

public sealed class McpServerTests
{
    private static readonly object[] Sections =
    [
        new { kind = "verse", text = "First line é\nSecond line" },
        new { kind = "chorus", text = "Invented chorus" },
        new { kind = "verse", text = "Third line" },
    ];

    [Fact]
    public async Task The_tools_are_described_well_enough_for_an_assistant()
    {
        await using var host = new McpHost();
        McpClient client = await host.StdioAsync(await host.KeyAsync());
        Assert.Equal("pfc-central", client.ServerInfo!.Name);
        Assert.Contains("central_create_service", client.ServerInstructions, StringComparison.Ordinal);

        IList<McpClientTool> tools = await client.ListToolsAsync();
        Assert.Equal(19, tools.Count);
        foreach (Tool tool in tools.Select(t => t.ProtocolTool))
        {
            Assert.StartsWith("central_", tool.Name, StringComparison.Ordinal);
            Assert.False(string.IsNullOrEmpty(tool.Description), tool.Name);
            Assert.False(string.IsNullOrEmpty(tool.Title ?? tool.Annotations?.Title), tool.Name);
            Assert.True(tool.Annotations?.ReadOnlyHint is true || tool.Annotations?.DestructiveHint is not null, tool.Name);

            // A nullable value is left out of an answer, so the schema may not require it: strict clients refuse the answer.
            CheckRequired(tool.Name, tool.OutputSchema!.Value);
            foreach (JsonProperty parameter in tool.InputSchema.GetProperty("properties").EnumerateObject())
            {
                Assert.True(parameter.Value.TryGetProperty("description", out _), $"{tool.Name}.{parameter.Name}");
            }
        }

        JsonElement kind = tools.Single(t => t.Name == "central_add_service_items").ProtocolTool.InputSchema.GetProperty("properties")
            .GetProperty("items").GetProperty("items").GetProperty("properties").GetProperty("kind");
        Assert.Equal(["song", "bible", "text", "media"], kind.GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
    }

    private static void CheckRequired(string path, JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (schema.TryGetProperty("properties", out JsonElement properties))
        {
            string?[] required = schema.TryGetProperty("required", out JsonElement names) ? [.. names.EnumerateArray().Select(n => n.GetString())] : [];
            foreach (JsonProperty property in properties.EnumerateObject())
            {
                bool nullable = property.Value.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.Array
                    && type.EnumerateArray().Any(t => t.GetString() == "null");
                Assert.False(nullable && required.Contains(property.Name), $"{path}.{property.Name} is required and can be missing");
                CheckRequired($"{path}.{property.Name}", property.Value);
            }
        }

        if (schema.TryGetProperty("items", out JsonElement items))
        {
            CheckRequired(path + "[]", items);
        }
    }

    [Fact]
    public async Task An_assistant_plans_a_service_from_start_to_end()
    {
        await using var host = new McpHost();
        McpClient client = await host.StdioAsync(await host.KeyAsync());
        Assert.True((await client.UseAsync("central_get_status")).GetProperty("canWriteServices").GetBoolean());

        // A song, with the numbers of the verses counted for it.
        JsonElement song = await client.UseAsync("central_create_song", new
        {
            title = "Invented song", sections = Sections, songbook = "Invented", songbookNumber = 12,
            arrangements = new[] { new { name = "Short", sectionLabels = new[] { "V1", "R" } } },
        });
        string songId = song.GetProperty("songId").GetString()!;
        Assert.Equal(["V1", "R", "V2"], song.GetProperty("sections").EnumerateArray().Select(s => s.GetProperty("label").GetString()));
        JsonElement found = await client.UseAsync("central_search_songs", new { search = "invented 12" });
        Assert.Equal("First line é", Assert.Single(found.GetProperty("songs").EnumerateArray()).GetProperty("firstLine").GetString());

        // A service with one of every kind.
        await AddBibleAsync(host);
        Guid mediaId = await AddMediaAsync(host);
        JsonElement service = await client.UseAsync("central_create_service", new { name = "Morning", date = "2027-01-10", startTime = "10:00" });
        string serviceId = service.GetProperty("serviceId").GetString()!;
        Assert.Equal(("draft", "10:00"), (service.GetProperty("status").GetString(), service.GetProperty("startTime").GetString()));
        await client.UseAsync("central_add_service_items", new { serviceId, items = new[] { new { kind = "song", songId, arrangement = "Short" } } });
        string translationId = Assert.Single((await client.UseAsync("central_list_bibles")).GetProperty("bibles").EnumerateArray()).GetProperty("translationId").GetString()!;
        JsonElement passage = await client.UseAsync("central_read_bible", new { translationId, reference = "Joh 3:16" });
        Assert.Equal("John 3:16", passage.GetProperty("reference").GetString());
        await client.UseAsync("central_add_service_items", new { serviceId, items = new[] { new { kind = "bible", translationId, reference = "Joh 3:16" } } });
        await client.UseAsync("central_add_service_items", new { serviceId, items = new[] { new { kind = "text", title = "Welcome", slides = new[] { "Good morning" } } }, position = 1 });
        service = await client.UseAsync("central_add_service_items", new { serviceId, items = new[] { new { kind = "media", mediaId } } });
        Assert.Equal(["Welcome", "Invented 12 · Invented song", "John 3:16", "picture.png"], Titles(service));

        // Moving, changing and removing items.
        string first = Item(service, 0);
        service = await client.UseAsync("central_move_service_item", new { serviceId, itemId = first, position = 4 });
        Assert.Equal(["Invented 12 · Invented song", "John 3:16", "picture.png", "Welcome"], Titles(service));
        service = await client.UseAsync("central_update_service_item", new { serviceId, itemId = first, title = "Goodbye", note = "Softly" });
        Assert.Equal("Goodbye", Titles(service)[3]);
        Assert.Equal("Good morning", service.GetProperty("items")[3].GetProperty("slides")[0].GetString());
        service = await client.UseAsync("central_update_service_item", new { serviceId, itemId = first, note = "" });
        Assert.False(service.GetProperty("items")[3].TryGetProperty("note", out _));
        service = await client.UseAsync("central_remove_service_item", new { serviceId, itemId = Item(service, 2) });
        Assert.Equal(3, Titles(service).Length);
        service = await client.UseAsync("central_update_service", new { serviceId, status = "ready", people = new[] { new { role = "Sound", name = "Someone" } } });
        Assert.Equal(("ready", "Morning"), (service.GetProperty("status").GetString(), service.GetProperty("name").GetString()));
        Assert.Contains(service.GetProperty("findings").EnumerateArray(), f => f.GetProperty("severity").GetString() == "warning");

        // Next week from this one.
        JsonElement copy = await client.UseAsync("central_create_service", new { name = "Next", date = "2027-01-17", copyFromServiceId = serviceId, startTime = "09:30" });
        Assert.Equal(0, copy.GetProperty("people").GetArrayLength());
        Assert.Equal((3, "09:30", "draft"), (Titles(copy).Length, copy.GetProperty("startTime").GetString(), copy.GetProperty("status").GetString()));
        JsonElement list = await client.UseAsync("central_list_services", new { from = "2027-01-11", to = "2027-01-31", status = "draft" });
        Assert.Equal("Next", Assert.Single(list.GetProperty("services").EnumerateArray()).GetProperty("name").GetString());

        // The song is in use, so it stays; the copy can go.
        Assert.Contains("Morning", await client.RefusedAsync("central_delete_song", new { songId, revision = song.GetProperty("revision").GetInt64() }), StringComparison.Ordinal);
        await client.UseAsync("central_delete_service", new { serviceId = copy.GetProperty("serviceId").GetString(), revision = copy.GetProperty("revision").GetInt64() });
        Assert.Equal(1, (await client.UseAsync("central_list_services")).GetProperty("total").GetInt32());
        Assert.Equal(0, (await client.UseAsync("central_list_themes")).GetProperty("themes").GetArrayLength());
        Assert.Equal(1, (await client.UseAsync("central_search_media", new { search = "picture" })).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task A_song_keeps_what_is_not_named_and_newer_changes()
    {
        await using var host = new McpHost();
        McpClient client = await host.StdioAsync(await host.KeyAsync());
        JsonElement song = await client.UseAsync("central_create_song", new { title = "Song", sections = Sections, copyright = "Someone", songbook = "Book", songbookNumber = 3 });
        string songId = song.GetProperty("songId").GetString()!;
        long revision = song.GetProperty("revision").GetInt64();
        JsonElement changed = await client.UseAsync("central_update_song", new { songId, revision, title = "Other", copyright = "", songbookNumber = 0 });
        Assert.Equal(("Other", 3, "Book"), (changed.GetProperty("title").GetString(), changed.GetProperty("sections").GetArrayLength(), changed.GetProperty("songbook").GetString()));
        Assert.False(changed.TryGetProperty("copyright", out _));
        Assert.False(changed.TryGetProperty("songbookNumber", out _));
        Assert.Contains("Read it again", await client.RefusedAsync("central_update_song", new { songId, revision, title = "Late" }), StringComparison.Ordinal);
        Assert.True((await client.UseAsync("central_delete_song", new { songId, revision = changed.GetProperty("revision").GetInt64() })).GetProperty("isDeleted").GetBoolean());
    }

    [Fact]
    public async Task Refusals_tell_the_assistant_what_to_do()
    {
        await using var host = new McpHost();
        McpClient client = await host.StdioAsync(await host.KeyAsync());
        string serviceId = (await client.UseAsync("central_create_service", new { name = "Service", date = "2027-01-10" })).GetProperty("serviceId").GetString()!;
        async Task Refuses(string part, string tool, object arguments) =>
            Assert.Contains(part, await client.RefusedAsync(tool, arguments), StringComparison.Ordinal);

        await Refuses("There is no such song", "central_get_song", new { songId = Guid.NewGuid() });
        await Refuses("Entry 1", "central_add_service_items", new { serviceId, items = new[] { new { kind = "song", songId = Guid.NewGuid() } } });
        await Refuses("kind song has no slides", "central_add_service_items", new { serviceId, items = new[] { new { kind = "song", slides = new[] { "x" } } } });
        await Refuses("items[0].kind is one of", "central_add_service_items", new { serviceId, items = new[] { new { kind = "prayer" } } });
        await Refuses("items[0].song", "central_add_service_items", new { serviceId, items = new[] { new { kind = "song", song = "x" } } });
        await Refuses("central_get_service", "central_remove_service_item", new { serviceId, itemId = "x" });
        await Refuses("position is 1 to 1", "central_add_service_items", new { serviceId, items = new[] { new { kind = "text", title = "x", slides = new[] { "x" } } }, position = 3 });
        await Refuses("HH:mm", "central_update_service", new { serviceId, startTime = "ten" });
        await Refuses("songId", "central_get_song", new { songId = "psalm 23" });
        await Refuses("songId", "central_get_song", new { });
        await Refuses("date", "central_create_service", new { name = "x", date = "next Sunday" });
    }

    [Fact]
    public async Task Changes_at_the_same_moment_are_all_kept()
    {
        await using var host = new McpHost();
        McpClient client = await host.StdioAsync(await host.KeyAsync());
        string serviceId = (await client.UseAsync("central_create_service", new { name = "Service", date = "2027-01-10" })).GetProperty("serviceId").GetString()!;
        await Task.WhenAll(Enumerable.Range(1, 12).Select(i =>
            client.UseAsync("central_add_service_items", new { serviceId, items = new[] { new { kind = "text", title = "Item " + i, slides = new[] { "x" } } } })));
        Assert.Equal(12, Titles(await client.UseAsync("central_get_service", new { serviceId })).Distinct().Count());

        // Through two programs they only see each other's changes on the server.
        McpClient other = await host.StdioAsync(await host.KeyAsync());
        await Task.WhenAll(new[] { client, other }.SelectMany((c, n) => Enumerable.Range(1, 5).Select(i =>
            c.UseAsync("central_add_service_items", new { serviceId, items = new[] { new { kind = "text", title = $"More {n} {i}" } } }))));
        Assert.Equal(22, Titles(await client.UseAsync("central_get_service", new { serviceId })).Distinct().Count());
    }

    [Fact]
    public async Task A_change_that_was_saved_is_never_reported_as_failed_and_unknown_fields_stay()
    {
        // A server of a later version: it has a field more, and cannot answer the check.
        var stored = JsonNode.Parse("""
            { "id": "5b1f7a52-1c5e-4d5e-9d5a-0a2f0c1b2d3e", "revision": 4, "createdAt": "2027-01-01T00:00:00Z", "updatedAt": "2027-01-01T00:00:00Z", "updatedBy": "x",
              "content": { "name": "Service", "date": "2027-01-10", "status": "draft", "people": [], "colour": "purple",
                "entries": [ { "id": "a", "kind": "text", "title": "One", "slides": [], "seconds": 30 } ] } }
            """)!.AsObject();
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using WebApplication later = builder.Build();
        later.MapGet("/api/v1/services/{id}", () => Results.Json(stored));
        later.MapPut("/api/v1/services/{id}", (JsonObject content) =>
        {
            stored["content"] = content.DeepClone();
            return Results.Json(stored);
        });
        await later.StartAsync();

        await using var host = new McpHost();
        McpClient client = await host.StdioAsync("pfc_invented", (McpSettings.UrlVariable, later.Urls.Single()));
        JsonElement answer = await client.UseAsync(
            "central_add_service_items", new { serviceId = stored["id"]!.GetValue<string>(), items = new[] { new { kind = "text", title = "Zero" } }, position = 1 });
        Assert.Equal(["Zero", "One"], Titles(answer));
        Assert.Contains("is saved", answer.GetProperty("findings")[0].GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal("purple", stored["content"]!["colour"]!.GetValue<string>());
        Assert.Equal(30, stored["content"]!["entries"]![1]!["seconds"]!.GetValue<int>());
    }

    [Fact]
    public async Task Read_only_means_no_tools_that_change_and_no_rights_to()
    {
        await using var host = new McpHost();
        McpClient reader = await host.StdioAsync(await host.KeyAsync(), (McpSettings.ReadOnlyVariable, "true"));
        IList<McpClientTool> tools = await reader.ListToolsAsync();
        Assert.Equal(9, tools.Count);
        Assert.All(tools, t => Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint));

        McpClient weak = await host.StdioAsync(await host.KeyAsync(canWrite: false));
        Assert.Contains("read-only key", await weak.RefusedAsync("central_create_service", new { name = "x", date = "2027-01-10" }), StringComparison.Ordinal);
        McpClient wrong = await host.StdioAsync("pfc_invented");
        Assert.Contains("not accepted", await wrong.RefusedAsync("central_get_status"), StringComparison.Ordinal);
        McpClient lost = await host.StdioAsync("pfc_invented", (McpSettings.UrlVariable, "http://127.0.0.1:1"));
        Assert.Contains("cannot be reached", await lost.RefusedAsync("central_get_status"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Over_http_every_client_works_with_its_own_key()
    {
        await using var host = new McpHost();
        Uri endpoint = await host.HttpAsync();
        using var http = new HttpClient();
        using (HttpResponseMessage healthy = await http.GetAsync(new Uri(endpoint, "/healthz")))
        {
            Assert.Equal(HttpStatusCode.OK, healthy.StatusCode);
        }

        using (var body = new StringContent("{}", Encoding.UTF8, "application/json"))
        using (HttpResponseMessage refused = await http.PostAsync(endpoint, body))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            Assert.Equal("Bearer", refused.Headers.WwwAuthenticate.ToString());
        }

        McpClient planner = await host.ConnectAsync(endpoint, await host.KeyAsync(UserRoles.ServicePlanner));
        McpClient viewer = await host.ConnectAsync(endpoint, await host.KeyAsync(UserRoles.Viewer));
        JsonElement[] both = await Task.WhenAll(planner.UseAsync("central_get_status"), viewer.UseAsync("central_get_status"));
        Assert.Equal([true, false], both.Select(s => s.GetProperty("canWriteServices").GetBoolean()));
        Assert.NotEqual(both[0].GetProperty("account").GetString(), both[1].GetProperty("account").GetString());
        await planner.UseAsync("central_create_service", new { name = "x", date = "2027-01-10" });
        await viewer.RefusedAsync("central_create_service", new { name = "x", date = "2027-01-10" });
    }

    [Fact]
    public async Task With_an_identity_provider_only_its_tokens_for_this_server_count()
    {
        await using var host = new McpHost();
        await using var provider = await FakeProvider.StartAsync();
        Uri endpoint = await host.HttpAsync(
            (McpSettings.KeyVariable, await host.KeyAsync()), (McpSettings.AuthorityVariable, provider.Issuer), (McpSettings.AudienceVariable, "pfc-mcp"),
            (McpSettings.PublicUrlVariable, "https://mcp.example.org/mcp"));

        using var http = new HttpClient();
        foreach (string? bearer in new[] { null, await host.KeyAsync(), provider.Token("something-else"), provider.Token("pfc-mcp", ended: true) })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            request.Headers.Authorization = bearer is null ? null : new("Bearer", bearer);
            using HttpResponseMessage refused = await http.SendAsync(request);
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            string where = Assert.Single(refused.Headers.WwwAuthenticate).Parameter!;
            Assert.Equal("resource_metadata=\"https://mcp.example.org/.well-known/oauth-protected-resource/mcp\"", where);
        }

        string metadata = await http.GetStringAsync(new Uri(endpoint, "/.well-known/oauth-protected-resource/mcp"));
        using JsonDocument document = JsonDocument.Parse(metadata);
        Assert.Equal("https://mcp.example.org/mcp", document.RootElement.GetProperty("resource").GetString());
        Assert.Equal(provider.Issuer, document.RootElement.GetProperty("authorization_servers")[0].GetString());

        McpClient client = await host.ConnectAsync(endpoint, provider.Token("pfc-mcp"));
        Assert.Equal("Assistant", (await client.UseAsync("central_get_status")).GetProperty("keyName").GetString());
    }

    private static string[] Titles(JsonElement service) => [.. service.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()!)];

    private static string Item(JsonElement service, int index) => service.GetProperty("items")[index].GetProperty("itemId").GetString()!;

    private static async Task<HttpClient> ApiAsync(McpHost host)
    {
        var http = new HttpClient { BaseAddress = new Uri(host.CentralUrl) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", await host.KeyAsync());
        return http;
    }

    private static async Task AddBibleAsync(McpHost host)
    {
        const string Xml = """
            <XMLBIBLE biblename="Invented"><INFORMATION><title>Invented Bible</title><language>ENG</language></INFORMATION>
            <BIBLEBOOK bnumber="43"><CHAPTER cnumber="3"><VERS vnumber="16">Invented verse.</VERS></CHAPTER></BIBLEBOOK></XMLBIBLE>
            """;
        using HttpClient http = await ApiAsync(host);
        using var body = new StringContent(Xml, Encoding.UTF8, "application/xml");
        using HttpResponseMessage response = await http.PostAsync(new Uri(LibraryApi.BasePath + "/bibles?translationId=INV", UriKind.Relative), body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<Guid> AddMediaAsync(McpHost host)
    {
        using HttpClient http = await ApiAsync(host);
        using var body = new ByteArrayContent([1, 2, 3]);
        using HttpResponseMessage response = await http.PostAsync(new Uri(LibraryApi.BasePath + "/media?fileName=picture.png", UriKind.Relative), body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using JsonDocument item = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return item.RootElement.GetProperty("id").GetGuid();
    }
}
