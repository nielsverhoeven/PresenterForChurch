// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Pfc.Central.Editing;
using Pfc.Central.Persistence;
using Pfc.Central.Services;

namespace Pfc.Central.Tests;

public sealed partial class PhotoTests
{
    /// <summary>The start of a JPEG of the given size, enough for the server; <paramref name="seed"/> makes files differ.</summary>
    internal static byte[] Jpeg(int width = UserService.PhotoSize, int height = UserService.PhotoSize, byte seed = 0) =>
        [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x03, seed, 0xFF, 0xC0, 0x00, 0x11, 8,
            (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3];

    private static async Task<string> PostAsync(HttpClient browser, byte[]? photo, string action = "/account/photo", bool withToken = true)
    {
        Match token = TokenRegex().Match(await browser.GetStringAsync("/account"));
        using var form = new MultipartFormDataContent();
        if (withToken)
        {
            form.Add(new StringContent(token.Groups[1].Value), "__RequestVerificationToken");
        }

        if (photo is not null)
        {
            var file = new ByteArrayContent(photo);
            file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            form.Add(file, "photo", "photo.jpg");
        }

        using HttpResponseMessage response = await browser.PostAsync(action, form);
        return response.StatusCode == HttpStatusCode.Redirect ? response.Headers.Location!.OriginalString : response.StatusCode.ToString();
    }

    private static async Task<(HttpClient Browser, UserInfo User)> PersonAsync(CentralFactory server, string email, UserRoles roles)
    {
        UserInfo user = await server.Get<UserService>().CreateAsync(email, "Some Person", CentralFactory.AdminPassword, roles, "test");
        HttpClient browser = server.Browser();
        using HttpResponseMessage signedIn = await CentralFactory.SignInAsync(browser, email);
        return (browser, user);
    }

    [Theory]
    [MemberData(nameof(AccountTests.AllProviders), MemberType = typeof(AccountTests))]
    public async Task A_person_sets_replaces_and_removes_a_photo(string provider)
    {
        await using var server = new CentralFactory(provider);
        (HttpClient browser, UserInfo user) = await PersonAsync(server, "person@example.org", UserRoles.Viewer);
        string url = $"/users/{user.Id}/photo";
        Assert.Contains(">SP</span>", await browser.GetStringAsync("/account"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(url)).StatusCode);

        Assert.Equal("/account?changed=photo", await PostAsync(browser, Jpeg(seed: 1)));
        Assert.Contains($"src=\"{url}?v=", await browser.GetStringAsync("/"), StringComparison.Ordinal);
        EntityTagHeaderValue tag;
        using (HttpResponseMessage shown = await browser.GetAsync(url))
        {
            Assert.Equal("image/jpeg", shown.Content.Headers.ContentType?.MediaType);
            Assert.Equal(Jpeg(seed: 1), await shown.Content.ReadAsByteArrayAsync());
            Assert.True(shown.Headers.CacheControl is { Private: true, NoCache: true });
            tag = shown.Headers.ETag!;
        }

        Assert.Equal("/account?changed=photo", await PostAsync(browser, Jpeg(seed: 2)));
        using (var again = new HttpRequestMessage(HttpMethod.Get, url))
        {
            again.Headers.IfNoneMatch.Add(tag);
            using HttpResponseMessage replaced = await browser.SendAsync(again);
            Assert.Equal(Jpeg(seed: 2), await replaced.Content.ReadAsByteArrayAsync());
        }

        Assert.Equal("/account?changed=photo-removed", await PostAsync(browser, null, "/account/photo/remove"));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(url)).StatusCode);
        Assert.Null((await server.Get<UserService>().GetAsync(user.Id))!.PhotoVersion);
    }

    [Fact]
    public async Task Only_the_person_and_administrators_see_a_photo()
    {
        await using var server = new CentralFactory();
        (_, UserInfo user) = await PersonAsync(server, "person@example.org", UserRoles.None);
        await server.Get<UserService>().SetOwnPhotoAsync(user.Id, Jpeg());
        string url = $"/users/{user.Id}/photo";

        (HttpClient other, _) = await PersonAsync(server, "other@example.org", UserRoles.Viewer | UserRoles.LibraryEditor);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await server.Browser().GetAsync(url)).StatusCode);

        HttpClient admin = server.Browser();
        using HttpResponseMessage signedIn = await CentralFactory.SignInAsync(admin);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(url)).StatusCode);
        Assert.Contains($"src=\"{url}?v=", await admin.GetStringAsync("/users"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Other_files_and_forged_posts_change_nothing()
    {
        await using var server = new CentralFactory();
        (HttpClient browser, UserInfo user) = await PersonAsync(server, "person@example.org", UserRoles.Viewer);
        byte[] svg = [.. "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8];
        byte[] tooLarge = [.. Jpeg(), .. new byte[UserService.MaxPhotoBytes]];
        foreach (byte[]? file in new[] { null, svg, Jpeg(width: 255), Jpeg(height: 4000), tooLarge })
        {
            Assert.Equal("/account?error=photo", await PostAsync(browser, file));
        }

        Assert.Equal("RequestEntityTooLarge", await PostAsync(browser, new byte[64 * 1024]));
        Assert.Equal("/account?error=expired", await PostAsync(browser, Jpeg(), withToken: false));
        Assert.Null((await server.Get<UserService>().GetAsync(user.Id))!.PhotoVersion);
    }

    [Theory]
    [InlineData("Anna de Vries", "AV")]
    [InlineData("  anna ", "A")]
    [InlineData("Émile Zola", "ÉZ")]
    [InlineData("", "?")]
    public void Without_a_photo_the_initials_show(string name, string initials) => Assert.Equal(initials, Format.Initials(name));

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenRegex();
}
