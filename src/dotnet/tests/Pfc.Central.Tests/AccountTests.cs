// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Text.RegularExpressions;
using Pfc.Central.Contracts;
using Pfc.Central.Persistence;
using Pfc.Central.Services;

namespace Pfc.Central.Tests;

public sealed class AccountTests
{
    public static TheoryData<string> AllProviders => Providers.All;

    private static Dictionary<string, string?> NoBootstrap => new()
    {
        ["Central:Bootstrap:AdminEmail"] = null,
        ["Central:Bootstrap:AdminPassword"] = null,
    };

    private static void Redirects(HttpResponseMessage response, string to)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        string location = response.Headers.Location!.OriginalString;
        Assert.Equal(to, location.StartsWith("http://localhost", StringComparison.Ordinal) ? location["http://localhost".Length..] : location);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Sign_in_shows_the_dashboard_and_sign_out_ends_it(string provider)
    {
        await using var server = new CentralFactory(provider);
        await server.Get<LibraryStore>().UpsertAsync(ItemKinds.Song, null, CentralFactory.Song("Listed song"), null, "test");
        HttpClient browser = server.Browser();
        using (HttpResponseMessage anonymous = await browser.GetAsync("/"))
        {
            Redirects(anonymous, "/login?ReturnUrl=%2F");
        }

        using (HttpResponseMessage signedIn = await CentralFactory.SignInAsync(browser))
        {
            Redirects(signedIn, "/");
            string cookie = signedIn.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("pfc_central=", StringComparison.Ordinal));
            Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        }

        string dashboard = await browser.GetStringAsync("/");
        Assert.Contains("Recent activity", dashboard, StringComparison.Ordinal);
        Assert.Contains("Listed song", dashboard, StringComparison.Ordinal);
        Assert.Contains("href=\"/devices\"", dashboard, StringComparison.Ordinal);

        using (HttpResponseMessage signedOut = await CentralFactory.SubmitAsync(browser, "/", "/logout", []))
        {
            Redirects(signedOut, "/login");
        }

        using HttpResponseMessage after = await browser.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
    }

    [Fact]
    public async Task Sign_in_failures_look_alike_and_never_redirect_elsewhere()
    {
        await using var server = new CentralFactory();
        HttpClient browser = server.Browser();
        using (HttpResponseMessage wrong = await CentralFactory.SignInAsync(browser, password: "wrong-password-here"))
        using (HttpResponseMessage unknown = await CentralFactory.SignInAsync(browser, email: "nobody@example.org"))
        {
            Redirects(wrong, "/login?error=1");
            Redirects(unknown, "/login?error=1");
        }

        Assert.Contains("Sign-in failed", await browser.GetStringAsync("/login?error=1"), StringComparison.Ordinal);
        foreach (string elsewhere in new[] { "https://example.org/", "//example.org", "/\\example.org" })
        {
            using HttpResponseMessage ok = await CentralFactory.SignInAsync(server.Browser(), returnUrl: elsewhere);
            Redirects(ok, "/");
        }

        // A post without the antiforgery token changes nothing.
        using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["email"] = CentralFactory.AdminEmail, ["password"] = CentralFactory.AdminPassword });
        using HttpResponseMessage forged = await server.Browser().PostAsync("/account/login", content);
        Redirects(forged, "/login?error=expired");
        Assert.False(forged.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies) && cookies.Any(c => c.StartsWith("pfc_central=", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Sign_in_posts_are_rate_limited()
    {
        await using var server = new CentralFactory();
        HttpClient browser = server.Browser();
        for (int i = 0; i < 10; i++)
        {
            using HttpResponseMessage r = await CentralFactory.SignInAsync(browser, email: "nobody@example.org");
            Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        }

        using HttpResponseMessage limited = await CentralFactory.SignInAsync(browser);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Failures_slow_guessing_down_without_locking_anyone_out(string provider)
    {
        await using var server = new CentralFactory(provider);
        UserService users = server.Get<UserService>();
        Task<SignInOutcome> Try(string password, string address = " Admin@Example.org ") => users.VerifySignInAsync(address, password);

        // A known and an unknown address answer alike all the way.
        foreach (string address in new[] { " Admin@Example.org ", "nobody@example.org" })
        {
            for (int i = 1; i <= 5; i++)
            {
                Assert.Equal(SignInStatus.Failed, (await Try("nope", address)).Status);
            }

            Assert.Equal(SignInStatus.Throttled, (await Try("nope", address)).Status);
            foreach (int wait in new[] { 1, 2, 4, 8, 16, 30, 30 })
            {
                server.Clock.Advance(TimeSpan.FromSeconds(wait - 0.5));
                Assert.Equal(SignInStatus.Throttled, (await Try("nope", address)).Status);
                server.Clock.Advance(TimeSpan.FromSeconds(0.5));
                Assert.Equal(SignInStatus.Failed, (await Try("nope", address)).Status);
            }
        }

        // The right password: refused unseen while waiting, then accepted, however many failures came before.
        Assert.Equal(SignInStatus.Failed, (await Try("nope")).Status);
        Assert.Equal(SignInStatus.Throttled, (await Try(CentralFactory.AdminPassword)).Status);
        server.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(SignInStatus.Success, (await Try(CentralFactory.AdminPassword)).Status);
        Assert.Equal(SignInStatus.Failed, (await Try("nope")).Status);
        Assert.Equal(SignInStatus.Success, (await Try(CentralFactory.AdminPassword)).Status);
    }

    [Fact]
    public async Task The_page_says_to_try_again_in_a_moment()
    {
        await using var server = new CentralFactory();
        HttpClient browser = server.Browser();
        for (int i = 0; i < 5; i++)
        {
            using HttpResponseMessage wrong = await CentralFactory.SignInAsync(browser, password: "wrong-password-here");
        }

        using HttpResponseMessage soon = await CentralFactory.SignInAsync(browser);
        Redirects(soon, "/login?error=throttled");
        Assert.Contains("Too many attempts; try again in a moment", await browser.GetStringAsync("/login?error=throttled"), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task The_last_enabled_admin_stays(string provider)
    {
        await using var server = new CentralFactory(provider);
        UserService users = server.Get<UserService>();
        UserInfo admin = Assert.Single(await users.ListAsync());

        await Assert.ThrowsAsync<CentralException>(() => users.DeleteAsync(admin.Id, "test"));
        await Assert.ThrowsAsync<CentralException>(() => users.UpdateAsync(admin.Id, "A", UserRoles.Admin, disabled: true, "test"));
        await Assert.ThrowsAsync<CentralException>(() => users.UpdateAsync(admin.Id, "A", UserRoles.LibraryEditor, disabled: false, "test"));
        await Assert.ThrowsAsync<CentralException>(() => users.CreateAsync("b@example.org", "B", "short", UserRoles.Admin, "test"));
        await Assert.ThrowsAsync<CentralException>(() => users.CreateAsync(" ADMIN@example.org", "B", "long-enough-password", UserRoles.Admin, "test"));
        await Assert.ThrowsAsync<CentralException>(() => users.CreateAsync("not-an-address", "B", "long-enough-password", UserRoles.Admin, "test"));

        UserInfo second = await users.CreateAsync("second@example.org", "Second", "long-enough-password", UserRoles.Admin, "test");
        await users.UpdateAsync(second.Id, "Second", UserRoles.Admin, disabled: true, "test");
        await Assert.ThrowsAsync<CentralException>(() => users.DeleteAsync(admin.Id, "test"));
        await users.UpdateAsync(second.Id, "Second", UserRoles.Admin, disabled: false, "test");
        await users.UpdateAsync(admin.Id, "A", UserRoles.Viewer, disabled: false, "test");
        await Assert.ThrowsAsync<CentralException>(() => users.DeleteAsync(second.Id, "test"));
        await users.DeleteAsync(admin.Id, "test");
        Assert.Single(await users.ListAsync());
    }

    [Fact]
    public async Task An_open_session_ends_when_the_account_changes()
    {
        await using var server = new CentralFactory();
        UserService users = server.Get<UserService>();
        UserInfo editor = await users.CreateAsync("editor@example.org", "Editor", "long-enough-password", UserRoles.LibraryEditor, "test");

        async Task<HttpClient> SignedIn(string password)
        {
            HttpClient browser = server.Browser();
            using HttpResponseMessage response = await CentralFactory.SignInAsync(browser, "editor@example.org", password);
            Redirects(response, "/");
            string html = await browser.GetStringAsync("/");
            Assert.DoesNotContain("href=\"/devices\"", html, StringComparison.Ordinal);
            return browser;
        }

        async Task Ended(HttpClient browser)
        {
            using HttpResponseMessage response = await browser.GetAsync("/");
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        }

        HttpClient first = await SignedIn("long-enough-password");
        await users.SetPasswordAsync(editor.Id, "another-long-password", "test");
        await Ended(first);

        HttpClient second = await SignedIn("another-long-password");
        await users.UpdateAsync(editor.Id, "Editor", UserRoles.Viewer, disabled: false, "test");
        await Ended(second);

        HttpClient third = await SignedIn("another-long-password");
        await users.UpdateAsync(editor.Id, "Editor", UserRoles.Viewer, disabled: true, "test");
        await Ended(third);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task First_start_without_bootstrap_asks_the_setup_code_from_the_log(string provider)
    {
        await using var server = new CentralFactory(provider, NoBootstrap);
        HttpClient browser = server.Browser();
        using (HttpResponseMessage login = await browser.GetAsync("/login"))
        {
            Redirects(login, "/setup");
        }

        string line = Assert.Single(server.Log, l => l.Contains("setup code", StringComparison.Ordinal));
        Assert.StartsWith("Warning:", line, StringComparison.Ordinal);
        string code = Regex.Match(line, "[2-9A-Z]{4}-[2-9A-Z]{4}-[2-9A-Z]{4}").Value;
        Task<HttpResponseMessage> Setup(string setupCode, string password) => CentralFactory.SubmitAsync(browser, "/setup", "/account/setup",
            new() { ["code"] = setupCode, ["email"] = "first@example.org", ["displayName"] = "First", ["password"] = password });

        using (HttpResponseMessage wrong = await Setup("AAAA-AAAA-AAAA", "long-enough-password"))
        {
            Redirects(wrong, "/setup?error=code");
        }

        using (HttpResponseMessage weak = await Setup(code, "short"))
        {
            Assert.StartsWith("/setup?error=input", weak.Headers.Location!.OriginalString, StringComparison.Ordinal);
        }

        using (HttpResponseMessage done = await Setup(code, "long-enough-password"))
        {
            Redirects(done, "/");
        }

        Assert.Contains("Recent activity", await browser.GetStringAsync("/"), StringComparison.Ordinal);
        Assert.Null(await server.Get<UserService>().CompleteSetupAsync(code, "x@example.org", "X", "long-enough-password"));
        using HttpResponseMessage gone = await server.Browser().GetAsync("/setup");
        Redirects(gone, "/login");
    }

    [Fact]
    public async Task A_bootstrap_password_that_is_too_short_stops_the_start()
    {
        await using var server = new CentralFactory(settings: new() { ["Central:Bootstrap:AdminPassword"] = "short" });
        Assert.ThrowsAny<Exception>(() => server.CreateClient());
    }

    [Fact]
    public async Task Static_files_and_the_blazor_script_are_served()
    {
        await using var server = new CentralFactory();
        HttpClient browser = server.Browser();
        string login = await browser.GetStringAsync("/login");
        Assert.DoesNotContain("<!--Blazor:", login, StringComparison.Ordinal);
        foreach (Match asset in Regex.Matches(login, "(?:src|href)=\"([^\"]*(?:blazor\\.web|app)[^\"]*\\.(?:js|css))\""))
        {
            using HttpResponseMessage response = await browser.GetAsync("/" + asset.Groups[1].Value);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }
}
