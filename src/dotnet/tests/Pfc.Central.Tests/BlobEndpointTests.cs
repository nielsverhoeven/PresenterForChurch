// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Net.Http.Headers;
using Pfc.Central.Contracts;
using Pfc.Central.Services;

namespace Pfc.Central.Tests;

public sealed class BlobEndpointTests
{
    private static readonly byte[] Content = [.. Enumerable.Range(0, 100).Select(i => (byte)i)];

    private static async Task<string> MediaAsync(CentralFactory server, string fileName, string contentType, byte[]? content = null)
    {
        string hash = await server.StoreBlobAsync(content ?? Content, contentType);
        await server.Get<LibraryStore>().UpsertAsync(ItemKinds.Media, null, new MediaPayload { FileName = fileName }, hash, "test");
        return hash;
    }

    private static async Task<HttpClient> SignedInAsync(CentralFactory server)
    {
        HttpClient browser = server.Browser();
        using HttpResponseMessage response = await CentralFactory.SignInAsync(browser);
        return browser;
    }

    [Fact]
    public async Task An_anonymous_request_gets_no_file()
    {
        await using var server = new CentralFactory();
        string hash = await MediaAsync(server, "picture.png", "image/png");
        using HttpResponseMessage response = await server.Browser().GetAsync("/files/" + hash);
        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.Redirect, HttpStatusCode.Unauthorized });
        Assert.NotEqual("image/png", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Unknown_and_unused_files_are_not_found()
    {
        await using var server = new CentralFactory();
        HttpClient browser = await SignedInAsync(server);
        string unused = await server.StoreBlobAsync(Content, "image/png");
        string deleted = await MediaAsync(server, "gone.png", "image/png", [9, 9, 9]);
        LibraryStore store = server.Get<LibraryStore>();
        LibraryEntry entry = (await store.ListAsync(ItemKinds.Media)).Items.Single();
        await store.DeleteAsync(entry.Id, "test");

        foreach (string hash in new[] { new string('a', 64), "not-a-hash", unused, deleted })
        {
            using HttpResponseMessage response = await browser.GetAsync("/files/" + hash);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task A_picture_is_shown_inline_and_is_asked_for_again()
    {
        await using var server = new CentralFactory();
        string hash = await MediaAsync(server, "picture.png", "image/png");
        HttpClient browser = await SignedInAsync(server);
        using HttpResponseMessage response = await browser.GetAsync("/files/" + hash);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType);
        Assert.Null(response.Content.Headers.ContentDisposition);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        CacheControlHeaderValue cache = response.Headers.CacheControl!;
        Assert.True(cache.Private);
        Assert.True(cache.NoCache);
        Assert.Null(cache.MaxAge);
        Assert.Equal(Content, await response.Content.ReadAsByteArrayAsync());

        using var again = new HttpRequestMessage(HttpMethod.Get, "/files/" + hash);
        again.Headers.IfNoneMatch.Add(response.Headers.ETag!);
        using HttpResponseMessage unchanged = await browser.SendAsync(again);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
        Assert.Empty(await unchanged.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("drawing.svg", "image/svg+xml")]
    [InlineData("page.html", "text/html")]
    [InlineData("data.bin", "application/octet-stream")]
    public async Task Anything_a_browser_could_run_is_a_download(string fileName, string contentType)
    {
        await using var server = new CentralFactory();
        string hash = await MediaAsync(server, fileName, contentType, "<script>1</script>"u8.ToArray());
        HttpClient browser = await SignedInAsync(server);
        using HttpResponseMessage response = await browser.GetAsync("/files/" + hash);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/octet-stream", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task A_range_of_a_file_can_be_asked_for()
    {
        await using var server = new CentralFactory();
        string hash = await MediaAsync(server, "clip.mp4", "video/mp4");
        HttpClient browser = await SignedInAsync(server);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/files/" + hash);
        request.Headers.Range = new RangeHeaderValue(10, 19);
        using HttpResponseMessage response = await browser.SendAsync(request);
        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal(Content[10..20], await response.Content.ReadAsByteArrayAsync());
    }
}
