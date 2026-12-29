// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using Microsoft.AspNetCore.Authorization;
using Pfc.Central.Auth;
using Pfc.Central.Persistence;
using Pfc.Central.Services;

namespace Pfc.Central.Tests;

public sealed class RoleTests
{
    private const string Password = "long-enough-password";

    private static readonly string[] Rights =
    [
        Policies.LibraryRead, Policies.LibraryWrite, Policies.ServicesWrite,
        Policies.ManageDevices, Policies.ManageUsers, Policies.ViewAudit, Policies.ManageSettings,
    ];

    // The table of design/08: role, then whether it has each of the rights above.
    public static TheoryData<UserRoles, bool[]> Table => new()
    {
        { UserRoles.None, [false, false, false, false, false, false, false] },
        { UserRoles.Viewer, [true, false, false, false, false, false, false] },
        { UserRoles.LibraryEditor, [true, true, false, false, false, false, false] },
        { UserRoles.ServicePlanner, [true, false, true, false, false, false, false] },
        { UserRoles.LibraryEditor | UserRoles.ServicePlanner, [true, true, true, false, false, false, false] },
        { UserRoles.Admin, [true, true, true, true, true, true, true] },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public async Task Each_role_has_its_rights_and_no_more(UserRoles roles, bool[] expected)
    {
        await using var server = new CentralFactory();
        IAuthorizationService authorization = server.Get<IAuthorizationService>();
        var principal = CentralClaims.PrincipalFor(
            new UserInfo(Guid.NewGuid(), "a@example.org", "A", roles, false, default, null, null, "s", true, false), DateTimeOffset.UnixEpoch);
        for (int i = 0; i < Rights.Length; i++)
        {
            Assert.Equal((Rights[i], expected[i]), (Rights[i], RolePermissions.Allows(roles, Rights[i])));
            Assert.Equal((Rights[i], expected[i]), (Rights[i], (await authorization.AuthorizeAsync(principal, null, Rights[i])).Succeeded));
        }
    }

    [Fact]
    public void Role_names_from_configuration_are_checked()
    {
        Assert.True(RolePermissions.TryParse("libraryeditor, ServicePlanner", out UserRoles roles));
        Assert.Equal(UserRoles.LibraryEditor | UserRoles.ServicePlanner, roles);
        foreach (string bad in new[] { "", "Editor", "8", "Admin,nobody", "None" })
        {
            Assert.False(RolePermissions.TryParse(bad, out _), bad);
        }
    }

    [Theory]
    [InlineData(UserRoles.Viewer, false)]
    [InlineData(UserRoles.LibraryEditor, false)]
    [InlineData(UserRoles.ServicePlanner, false)]
    [InlineData(UserRoles.Admin, true)]
    public async Task Pages_follow_the_rights(UserRoles roles, bool admin)
    {
        await using var server = new CentralFactory();
        HttpClient browser = await SignedInAsync(server, roles);
        string home = await browser.GetStringAsync("/");
        Assert.Contains("Overview", home, StringComparison.Ordinal);

        // The audit trail names people: only who may read it sees it on the overview.
        Assert.Equal(admin, home.Contains("Recent activity", StringComparison.Ordinal));
        Assert.Contains("href=\"/account\"", home, StringComparison.Ordinal);
        Assert.Contains("href=\"songs\"", home.Replace("href=\"/songs\"", "href=\"songs\"", StringComparison.Ordinal), StringComparison.Ordinal);
        foreach (string page in new[] { "/users", "/devices", "/activity" })
        {
            Assert.Equal(admin, home.Contains($"href=\"{page}\"", StringComparison.Ordinal));
            using HttpResponseMessage response = await browser.GetAsync(page);
            if (admin)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }
            else
            {
                Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
                Assert.Contains("/no-access", response.Headers.Location!.OriginalString, StringComparison.Ordinal);
            }
        }

        if (!admin)
        {
            Assert.Contains("Your roles do not include this", await browser.GetStringAsync("/no-access"), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task An_account_without_a_role_sees_only_that_it_has_no_access()
    {
        await using var server = new CentralFactory();
        await server.Get<LibraryStore>().UpsertAsync(Contracts.ItemKinds.Song, null, CentralFactory.Song("Secret title"), null, "test");
        HttpClient browser = await SignedInAsync(server, UserRoles.None);
        foreach (string page in new[] { "/", "/songs", "/services", "/bibles", "/themes", "/media", "/devices", "/users", "/activity" })
        {
            using HttpResponseMessage response = await browser.GetAsync(page);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Contains("/no-access", response.Headers.Location!.OriginalString, StringComparison.Ordinal);
        }

        string html = await browser.GetStringAsync("/no-access");
        Assert.Contains("No access yet", html, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/songs\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret title", html, StringComparison.Ordinal);
        Assert.Contains("My account", await browser.GetStringAsync("/account"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_users_page_lists_the_accounts()
    {
        await using var server = new CentralFactory();
        await server.Get<UserService>().CreateAsync("planner@example.org", "Planner", Password, UserRoles.ServicePlanner, "test");
        HttpClient browser = server.Browser();
        using (await CentralFactory.SignInAsync(browser))
        {
        }

        string html = await browser.GetStringAsync("/users");
        Assert.Contains("planner@example.org", html, StringComparison.Ordinal);
        Assert.Contains("Service planner", html, StringComparison.Ordinal);
        Assert.Contains("New local account", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_own_password_is_changed_with_the_current_one_and_the_sign_in_survives()
    {
        await using var server = new CentralFactory();
        HttpClient browser = await SignedInAsync(server, UserRoles.Viewer);
        HttpClient elsewhere = server.Browser();
        using (await CentralFactory.SignInAsync(elsewhere, "person@example.org", Password))
        {
        }

        async Task<string> Change(string current, string next, string again)
        {
            using HttpResponseMessage response = await CentralFactory.SubmitAsync(browser, "/account", "/account/password",
                new() { ["currentPassword"] = current, ["newPassword"] = next, ["repeatPassword"] = again });
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            return response.Headers.Location!.OriginalString;
        }

        Assert.Equal("/account?error=current", await Change("wrong-password-here", "another-long-password", "another-long-password"));
        Assert.Equal("/account?error=mismatch", await Change(Password, "another-long-password", "another-long-passwore"));
        Assert.Equal("/account?error=length", await Change(Password, "short", "short"));
        Assert.Equal("/account?changed=1", await Change(Password, "another-long-password", "another-long-password"));
        Assert.Contains("Your password is changed", await browser.GetStringAsync("/account?changed=1"), StringComparison.Ordinal);
        using (HttpResponseMessage ended = await elsewhere.GetAsync("/"))
        {
            Assert.Equal(HttpStatusCode.Redirect, ended.StatusCode);
        }

        UserService users = server.Get<UserService>();
        Assert.Equal(SignInStatus.Success, (await users.VerifySignInAsync("person@example.org", "another-long-password")).Status);
    }

    [Fact]
    public async Task Guessing_the_current_password_is_slowed_down()
    {
        await using var server = new CentralFactory();
        UserService users = server.Get<UserService>();
        UserInfo person = await users.CreateAsync("person@example.org", "Person", Password, UserRoles.Viewer, "test");
        for (int i = 1; i < UserService.MaxFailures; i++)
        {
            Assert.Equal(PasswordChange.WrongPassword, await users.ChangeOwnPasswordAsync(person.Id, "nope", "another-long-password"));
        }

        Assert.Equal(PasswordChange.WrongPassword, await users.ChangeOwnPasswordAsync(person.Id, "nope", "another-long-password"));
        Assert.Equal(PasswordChange.Throttled, await users.ChangeOwnPasswordAsync(person.Id, Password, "another-long-password"));
        server.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(PasswordChange.Changed, await users.ChangeOwnPasswordAsync(person.Id, Password, "another-long-password"));
    }

    private static async Task<HttpClient> SignedInAsync(CentralFactory server, UserRoles roles)
    {
        await server.Get<UserService>().CreateAsync("person@example.org", "Person", Password, roles, "test");
        HttpClient browser = server.Browser();
        using HttpResponseMessage response = await CentralFactory.SignInAsync(browser, "person@example.org", Password);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return browser;
    }
}
