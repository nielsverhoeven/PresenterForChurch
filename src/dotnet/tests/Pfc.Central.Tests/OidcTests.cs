// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using Pfc.Central.Persistence;
using Pfc.Central.Services;

namespace Pfc.Central.Tests;

/// <summary>The sign-in page and the whole round trip against <see cref="TestIdentityProvider"/>.</summary>
public sealed class OidcTests
{
    private const string Central = "http://localhost";

    private static Dictionary<string, string?> Settings(TestIdentityProvider provider, params (string Key, string? Value)[] more)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Central:Oidc:Enabled"] = "true",
            ["Central:Oidc:DisplayName"] = "Church account",
            ["Central:Oidc:Authority"] = provider.Issuer,
            ["Central:Oidc:ClientId"] = TestIdentityProvider.ClientId,
            ["Central:Oidc:ClientSecret"] = TestIdentityProvider.ClientSecret,
            ["Central:Oidc:RoleMap:pfc-admins"] = "Admin",
            ["Central:Oidc:RoleMap:pfc-planners"] = "ServicePlanner",
        };
        foreach ((string key, string? value) in more)
        {
            settings[key] = value;
        }

        return settings;
    }

    private static Dictionary<string, object> Person(string subject, params string[] groups) => new()
    {
        ["sub"] = subject,
        ["email"] = subject + "@example.org",
        ["email_verified"] = true,
        ["name"] = "Person " + subject,
        ["groups"] = groups,
    };

    private static string Path(Uri location) =>
        location.OriginalString.StartsWith(Central, StringComparison.Ordinal) ? location.OriginalString[Central.Length..] : location.OriginalString;

    /// <summary>Button, provider and callback. Returns where the callback sends the browser.</summary>
    private static async Task<string> RoundTripAsync(HttpClient browser, string returnUrl = "/")
    {
        using HttpResponseMessage challenge = await browser.GetAsync("/login/oidc?returnUrl=" + Uri.EscapeDataString(returnUrl));
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        string authorize = challenge.Headers.Location!.OriginalString;
        Assert.Contains("code_challenge_method=S256", authorize, StringComparison.Ordinal);
        Assert.Contains("response_type=code", authorize, StringComparison.Ordinal);

        using var outside = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using HttpResponseMessage back = await outside.GetAsync(authorize);
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        using HttpResponseMessage callback = await browser.GetAsync(back.Headers.Location!.PathAndQuery);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        return Path(callback.Headers.Location!);
    }

    [Fact]
    public async Task Sign_in_creates_the_account_applies_changes_and_signs_out_at_the_provider()
    {
        await using TestIdentityProvider provider = await TestIdentityProvider.StartAsync();
        await using var server = new CentralFactory(settings: Settings(provider));
        UserService users = server.Get<UserService>();
        HttpClient browser = server.Browser();

        provider.Person = Person("kim", "pfc-planners");
        Assert.Equal("/services", await RoundTripAsync(browser, "/services"));
        UserInfo kim = (await users.ListAsync()).Single(u => u.Email == "kim@example.org");
        Assert.Equal((UserRoles.ServicePlanner, "Person kim", true, false), (kim.Roles, kim.DisplayName, kim.IsExternal, kim.HasPassword));
        string home = await browser.GetStringAsync("/");
        Assert.Contains("Person kim", home, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/users\"", home, StringComparison.Ordinal);
        Assert.Contains("through the identity provider", await browser.GetStringAsync("/account"), StringComparison.Ordinal);

        // The role changes at the provider; here only the user information says so.
        provider.Person = new(Person("kim")) { ["groups"] = Array.Empty<string>() };
        provider.UserInfoOnly = new() { ["groups"] = new[] { "PFC-Admins" } };
        HttpClient second = server.Browser();
        Assert.Equal("/", await RoundTripAsync(second, "//elsewhere.example.org"));
        Assert.Equal(UserRoles.Admin, (await users.GetAsync(kim.Id))!.Roles);
        Assert.Equal(2, (await users.ListAsync()).Count);
        using (HttpResponseMessage old = await browser.GetAsync("/"))
        {
            Assert.Equal(HttpStatusCode.Redirect, old.StatusCode);
        }

        // Signing out: here, then by a page that navigates to the provider, and back to the sign-in page.
        using HttpResponseMessage signOut = await CentralFactory.SubmitAsync(second, "/", "/logout", []);
        Assert.Equal(HttpStatusCode.OK, signOut.StatusCode);
        string page = await signOut.Content.ReadAsStringAsync();
        string url = WebUtility.HtmlDecode(page.Split("url=")[1].Split('"')[0]);
        Assert.StartsWith(provider.Issuer + "/end?", url, StringComparison.Ordinal);
        using var outside = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using HttpResponseMessage atProvider = await outside.GetAsync(url);
        using HttpResponseMessage returned = await second.GetAsync(atProvider.Headers.Location!.PathAndQuery);
        Assert.Equal("/login", Path(returned.Headers.Location!));
        Dictionary<string, string> asked = Assert.Single(provider.SignOuts);
        Assert.Equal((TestIdentityProvider.ClientId, Central + "/signout-callback-oidc"), (asked["client_id"], asked["post_logout_redirect_uri"]));
        using HttpResponseMessage after = await second.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
    }

    [Fact]
    public async Task A_provider_without_end_session_only_signs_out_here_and_a_password_sign_in_never_leaves()
    {
        await using TestIdentityProvider provider = await TestIdentityProvider.StartAsync();
        provider.AdvertisesEndSession = false;
        await using var server = new CentralFactory(settings: Settings(provider));
        HttpClient browser = server.Browser();
        provider.Person = Person("kim");
        await RoundTripAsync(browser);
        using (HttpResponseMessage signOut = await CentralFactory.SubmitAsync(browser, "/no-access", "/logout", []))
        {
            Assert.Equal("/login", Path(signOut.Headers.Location!));
        }

        provider.AdvertisesEndSession = true;
        HttpClient local = server.Browser();
        using (await CentralFactory.SignInAsync(local))
        {
        }

        using HttpResponseMessage localOut = await CentralFactory.SubmitAsync(local, "/", "/logout", []);
        Assert.Equal("/login", Path(localOut.Headers.Location!));
        Assert.Empty(provider.SignOuts);
    }

    [Fact]
    public async Task A_person_without_a_mapping_lands_on_the_no_access_page()
    {
        await using TestIdentityProvider provider = await TestIdentityProvider.StartAsync();
        await using var server = new CentralFactory(settings: Settings(provider));
        HttpClient browser = server.Browser();
        provider.Person = Person("sam", "somebody-else");
        Assert.Equal("/", await RoundTripAsync(browser));
        using HttpResponseMessage home = await browser.GetAsync("/");
        Assert.Contains("/no-access", home.Headers.Location!.OriginalString, StringComparison.Ordinal);
        Assert.Contains("No access yet", await browser.GetStringAsync("/no-access"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Failures_end_on_the_sign_in_page()
    {
        await using TestIdentityProvider provider = await TestIdentityProvider.StartAsync();
        await using var server = new CentralFactory(settings: Settings(provider));
        provider.Error = "access_denied";
        Assert.Equal("/login?error=sso", await RoundTripAsync(server.Browser()));
        provider.Error = null;

        using (HttpResponseMessage forged = await server.Browser().GetAsync("/signin-oidc?code=x&state=y"))
        {
            Assert.Equal("/login?error=sso", Path(forged.Headers.Location!));
        }

        provider.Person = new(Person("kim")) { ["email_verified"] = false };
        HttpClient browser = server.Browser();
        Assert.Equal("/login?error=unverified", await RoundTripAsync(browser));
        using (HttpResponseMessage anonymous = await browser.GetAsync("/"))
        {
            Assert.Contains("/login", anonymous.Headers.Location!.OriginalString, StringComparison.Ordinal);
        }

        provider.Person = Person("kim");
        provider.Person.Remove("email");
        Assert.Equal("/login?error=noemail", await RoundTripAsync(server.Browser()));
        Assert.Single(await server.Get<UserService>().ListAsync());
        Assert.DoesNotContain(server.Log, l => l.Contains(TestIdentityProvider.ClientSecret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_provider_that_cannot_be_reached_is_reported_on_the_sign_in_page()
    {
        await using TestIdentityProvider provider = await TestIdentityProvider.StartAsync();
        Dictionary<string, string?> settings = Settings(provider, ("Central:Oidc:Authority", "http://127.0.0.1:1"));
        await using var server = new CentralFactory(settings: settings);
        using HttpResponseMessage challenge = await server.Browser().GetAsync("/login/oidc");
        Assert.Equal("/login?error=sso", Path(challenge.Headers.Location!));
    }

    [Fact]
    public async Task The_sign_in_page_has_the_button_only_with_a_provider()
    {
        await using var without = new CentralFactory();
        HttpClient browser = without.Browser();
        string plain = await browser.GetStringAsync("/login?local=1");
        Assert.DoesNotContain("/login/oidc", plain, StringComparison.Ordinal);
        Assert.Contains("name=\"password\"", plain, StringComparison.Ordinal);
        using HttpResponseMessage none = await browser.GetAsync("/login/oidc");
        Assert.NotEqual(HttpStatusCode.Redirect, none.StatusCode);

        await using TestIdentityProvider provider = await TestIdentityProvider.StartAsync();
        await using var with = new CentralFactory(settings: Settings(provider));
        string both = await with.Browser().GetStringAsync("/login?ReturnUrl=%2Fsongs");
        Assert.Contains("href=\"/login/oidc?returnUrl=%2Fsongs\"", both, StringComparison.Ordinal);
        Assert.Contains("Church account", both, StringComparison.Ordinal);
        Assert.Contains("name=\"password\"", both, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Without_local_sign_in_only_an_administrator_gets_in_by_the_back_door(bool breakGlass)
    {
        await using TestIdentityProvider provider = await TestIdentityProvider.StartAsync();
        await using var server = new CentralFactory(settings: Settings(provider,
            ("Central:Oidc:AllowLocalSignIn", "false"), ("Central:Oidc:BreakGlassLocalAdmin", breakGlass ? "true" : "false")));
        await server.Get<UserService>().CreateAsync("viewer@example.org", "Viewer", "long-enough-password", UserRoles.Viewer, "test");

        HttpClient browser = server.Browser();
        Assert.DoesNotContain("name=\"password\"", await browser.GetStringAsync("/login"), StringComparison.Ordinal);
        string back = await browser.GetStringAsync("/login?local=1");
        Assert.Equal(breakGlass, back.Contains("name=\"password\"", StringComparison.Ordinal));
        if (!breakGlass)
        {
            return;
        }

        async Task<string> Try(string email, string password)
        {
            using HttpResponseMessage response = await CentralFactory.SubmitAsync(server.Browser(), "/login?local=1", "/account/login",
                new() { ["email"] = email, ["password"] = password, ["returnUrl"] = string.Empty });
            return Path(response.Headers.Location!);
        }

        Assert.Equal("/login?error=1&local=1", await Try("viewer@example.org", "long-enough-password"));
        Assert.Equal("/", await Try(CentralFactory.AdminEmail, CentralFactory.AdminPassword));
    }

    [Theory]
    [InlineData("Central:Oidc:RoleMap:pfc-admins", "Boss")]
    [InlineData("Central:Oidc:DefaultRoles:0", "Editor")]
    [InlineData("Central:Oidc:ClientId", "")]
    [InlineData("Central:Oidc:Authority", "not an address")]
    public async Task Settings_that_cannot_work_stop_the_start(string key, string value)
    {
        await using TestIdentityProvider provider = await TestIdentityProvider.StartAsync();
        await using var server = new CentralFactory(settings: Settings(provider, (key, value)));
        Assert.ThrowsAny<Exception>(() => server.CreateClient());
    }
}
