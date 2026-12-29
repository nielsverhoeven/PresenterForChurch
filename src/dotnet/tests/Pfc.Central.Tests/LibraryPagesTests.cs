// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using Pfc.Central.Contracts;
using Pfc.Central.Persistence;
using Pfc.Central.Services;
using Pfc.Domain;

namespace Pfc.Central.Tests;

public sealed class LibraryPagesTests
{
    public static TheoryData<string, string> Pages => new()
    {
        { "/songs", "Songs" }, { "/bibles", "Bibles" }, { "/themes", "Themes" },
        { "/media", "Media" }, { "/devices", "Devices" }, { "/activity", "Activity" }, { "/api-keys", "API keys" },
    };

    private static async Task<HttpClient> SignedInAsync(CentralFactory server, string email = CentralFactory.AdminEmail, string password = CentralFactory.AdminPassword)
    {
        HttpClient browser = server.Browser();
        using HttpResponseMessage response = await CentralFactory.SignInAsync(browser, email, password);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return browser;
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public async Task A_page_shows_its_heading_to_an_admin(string path, string heading)
    {
        await using var server = new CentralFactory();
        HttpClient browser = await SignedInAsync(server);
        using HttpResponseMessage response = await browser.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string html = await response.Content.ReadAsStringAsync();
        Assert.Contains($">{heading}</h1>", html, StringComparison.Ordinal);
        Assert.Contains("css/library", html, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public async Task A_page_sends_an_anonymous_visitor_to_the_sign_in(string path, string heading)
    {
        await using var server = new CentralFactory();
        using HttpResponseMessage response = await server.Browser().GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/login?ReturnUrl=", response.Headers.Location!.OriginalString, StringComparison.Ordinal);
        Assert.DoesNotContain($">{heading}</h1>", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_viewer_reads_the_library_without_controls_and_gets_no_devices_or_activity()
    {
        await using var server = new CentralFactory();
        await server.Get<UserService>().CreateAsync("viewer@example.org", "Viewer", "long-enough-password", UserRoles.Viewer, "test");
        HttpClient browser = await SignedInAsync(server, "viewer@example.org", "long-enough-password");

        string songs = await browser.GetStringAsync("/songs");
        Assert.Contains(">Songs</h1>", songs, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/songs/new\"", songs, StringComparison.Ordinal);
        Assert.DoesNotContain("type=\"file\"", await browser.GetStringAsync("/media"), StringComparison.Ordinal);
        Assert.DoesNotContain("type=\"file\"", await browser.GetStringAsync("/bibles"), StringComparison.Ordinal);
        Assert.Contains("does not exist", await browser.GetStringAsync("/songs/new"), StringComparison.Ordinal);

        foreach (string path in new[] { "/devices", "/activity" })
        {
            using HttpResponseMessage response = await browser.GetAsync(path);
            Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task Lists_and_editors_show_what_is_stored()
    {
        await using var server = new CentralFactory();
        LibraryStore store = server.Get<LibraryStore>();
        UpsertResult song = await store.UpsertAsync(
            ItemKinds.Song, null, CentralFactory.Song("Invented hymn", "First line of an invented song"), null, "someone@example.org");
        string bibleBlob = await server.StoreBlobAsync("<XMLBIBLE/>"u8.ToArray(), "application/xml");
        await store.UpsertAsync(ItemKinds.Bible, null, new BiblePayload("INV", "Invented translation", "en", "Test only", 2), bibleBlob, "test");
        string mediaBlob = await server.StoreBlobAsync([1, 2, 3], "image/png");
        UpsertResult media = await store.UpsertAsync(
            ItemKinds.Media, null, new MediaPayload { FileName = "backdrop.png", MediaType = "image" }, mediaBlob, "test");
        UpsertResult theme = await store.UpsertAsync(
            ItemKinds.Theme, null, ThemePayload.From(Theme.Default with { Name = "Evening look" }, media.Item!.Id), null, "test");
        HttpClient browser = await SignedInAsync(server);

        string songs = await browser.GetStringAsync("/songs");
        Assert.Contains("Invented hymn", songs, StringComparison.Ordinal);
        Assert.Contains("First line of an invented song", songs, StringComparison.Ordinal);
        Assert.Contains("someone@example.org", songs, StringComparison.Ordinal);
        string editor = await browser.GetStringAsync($"/songs/{song.Item!.Id}");
        Assert.Contains(">Edit song</h1>", editor, StringComparison.Ordinal);
        Assert.Contains("value=\"Invented hymn\"", editor, StringComparison.Ordinal);
        string themes = await browser.GetStringAsync("/themes");
        Assert.Contains("Evening look", themes, StringComparison.Ordinal);
        Assert.Contains($"/files/{mediaBlob}", themes, StringComparison.Ordinal);
        string themeEditor = await browser.GetStringAsync($"/themes/{theme.Item!.Id}");
        Assert.Contains("value=\"Evening look\"", themeEditor, StringComparison.Ordinal);
        Assert.Contains($"/files/{mediaBlob}", themeEditor, StringComparison.Ordinal);
        Assert.Contains("(copy)", await browser.GetStringAsync($"/themes/new?from={theme.Item.Id}"), StringComparison.Ordinal);
        Assert.Contains("Invented translation", await browser.GetStringAsync("/bibles"), StringComparison.Ordinal);
        Assert.Contains($"/files/{mediaBlob}", await browser.GetStringAsync("/media"), StringComparison.Ordinal);
        Assert.Contains("backdrop.png", await browser.GetStringAsync("/activity"), StringComparison.Ordinal);
        Assert.Contains("does not exist", await browser.GetStringAsync("/songs/" + Guid.NewGuid()), StringComparison.Ordinal);
    }
}
