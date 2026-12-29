// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Pfc.Central.Auth;
using Pfc.Central.Contracts;
using Pfc.Central.Persistence;
using Pfc.Central.Services;
using Pfc.Domain;

namespace Pfc.Central.Tests;

public sealed class AdminRecoveryTests
{
    private const string Issuer = "https://id.example.org/";

    private static Dictionary<string, string?> Provider => new()
    {
        ["Central:Oidc:Enabled"] = "true",
        ["Central:Oidc:Authority"] = Issuer,
        ["Central:Oidc:ClientId"] = "test",
    };

    private static OidcOptions Options()
    {
        var options = new OidcOptions { Enabled = true };
        options.RoleMap["pfc-admins"] = "Admin";
        options.RoleMap["pfc-editors"] = "LibraryEditor";
        return options;
    }

    private static List<Claim> Claims(string subject, string email, string group) =>
        [new("sub", subject), new("email", email), new("email_verified", "true"), new("groups", group)];

    [Theory]
    [MemberData(nameof(AccountTests.AllProviders), MemberType = typeof(AccountTests))]
    public async Task With_an_identity_provider_an_admin_with_a_password_remains(string provider)
    {
        await using var server = new CentralFactory(provider, Provider);
        UserService users = server.Get<UserService>();
        ExternalSignIn signIn = server.Get<ExternalSignIn>();
        UserInfo local = Assert.Single(await users.ListAsync());
        await signIn.ResolveAsync(Claims("s1", "sso@example.org", "pfc-admins"), Issuer, Options());

        await Assert.ThrowsAsync<CentralException>(() => users.DeleteAsync(local.Id, "test"));
        await Assert.ThrowsAsync<CentralException>(() => users.UpdateAsync(local.Id, "A", UserRoles.Admin, disabled: true, "test"));
        CentralException refused = await Assert.ThrowsAsync<CentralException>(
            () => users.UpdateAsync(local.Id, "A", UserRoles.Viewer, disabled: false, "test"));
        Assert.Contains("password", refused.Message, StringComparison.Ordinal);

        // The provider takes the role away: the last administrator with a password keeps it.
        UserInfo synced = (await signIn.ResolveAsync(Claims("s2", local.Email, "pfc-editors"), Issuer, Options())).User!;
        Assert.Equal(UserRoles.Admin | UserRoles.LibraryEditor, synced.Roles);

        await users.CreateAsync("second@example.org", "Second", "long-enough-password", UserRoles.Admin, "test");
        await users.DeleteAsync(local.Id, "test");
    }

    [Fact]
    public async Task Recover_brings_the_bootstrap_admin_back()
    {
        string data = Path.Combine(Path.GetTempPath(), "pfc-central-tests", Guid.NewGuid().ToString("N"));
        const string NewPassword = "another-invented-password";
        try
        {
            await using (var first = new CentralFactory(dataDirectory: data))
            {
                UserService users = first.Get<UserService>();
                UserInfo admin = Assert.Single(await users.ListAsync());
                await users.CreateAsync("second@example.org", "Second", "long-enough-password", UserRoles.Admin, "test");
                await users.UpdateAsync(admin.Id, "A", UserRoles.Viewer, disabled: true, "test");
            }

            var settings = new Dictionary<string, string?> { ["Central:Bootstrap:AdminPassword"] = NewPassword };
            await using (var without = new CentralFactory(settings: settings, dataDirectory: data))
            {
                Assert.Equal(SignInStatus.Failed,
                    (await without.Get<UserService>().VerifySignInAsync(CentralFactory.AdminEmail, NewPassword)).Status);
            }

            settings["Central:Bootstrap:Recover"] = "true";
            await using var server = new CentralFactory(settings: settings, dataDirectory: data);
            SignInOutcome back = await server.Get<UserService>().VerifySignInAsync(CentralFactory.AdminEmail, NewPassword);
            Assert.Equal((SignInStatus.Success, false), (back.Status, back.User!.Disabled));
            Assert.True(back.User.Roles.HasFlag(UserRoles.Admin));
            Assert.Contains((await server.Get<AuditLog>().ListAsync()).Items, a => a.Action == "recovered");
            Assert.Contains(server.Log, l => l.StartsWith("Warning:", StringComparison.Ordinal) && l.Contains("Recover", StringComparison.Ordinal));
            Assert.DoesNotContain(server.Log, l => l.Contains(NewPassword, StringComparison.Ordinal));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(data, recursive: true);
        }
    }

    [Theory]
    [MemberData(nameof(AccountTests.AllProviders), MemberType = typeof(AccountTests))]
    public async Task An_unverified_address_from_the_provider_is_marked(string provider)
    {
        await using var server = new CentralFactory(provider);
        ExternalSignIn signIn = server.Get<ExternalSignIn>();
        UserInfo unknown = (await signIn.ResolveAsync([new("sub", "s1"), new("email", "chosen@example.org")], Issuer, Options())).User!;
        Assert.False(unknown.EmailVerified);
        UserInfo vouched = (await signIn.ResolveAsync(Claims("s2", "vouched@example.org", "pfc-editors"), Issuer, Options())).User!;
        Assert.True(vouched.EmailVerified);

        HttpClient browser = server.Browser();
        using HttpResponseMessage signedIn = await CentralFactory.SignInAsync(browser);
        string page = await browser.GetStringAsync("/users");
        Assert.Equal(2, page.Split("address not verified by the provider").Length);

        // A later sign-in that brings the claim settles it.
        UserInfo later = (await signIn.ResolveAsync(Claims("s1", "chosen@example.org", "pfc-editors"), Issuer, Options())).User!;
        Assert.True(later.EmailVerified);
    }

    [Theory]
    [MemberData(nameof(AccountTests.AllProviders), MemberType = typeof(AccountTests))]
    public async Task A_database_of_the_first_schema_is_upgraded(string provider) => await UpgradesAsync(provider, 1);

    [Theory]
    [MemberData(nameof(AccountTests.AllProviders), MemberType = typeof(AccountTests))]
    public async Task A_database_from_before_the_photos_is_upgraded(string provider) => await UpgradesAsync(provider, 2);

    [Theory]
    [MemberData(nameof(AccountTests.AllProviders), MemberType = typeof(AccountTests))]
    public async Task A_database_from_before_the_languages_is_upgraded(string provider) => await UpgradesAsync(provider, 3);

    [Theory]
    [MemberData(nameof(AccountTests.AllProviders), MemberType = typeof(AccountTests))]
    public async Task A_database_from_before_the_api_keys_is_upgraded(string provider) => await UpgradesAsync(provider, 4);

    private static async Task UpgradesAsync(string provider, int from)
    {
        await using var server = new CentralFactory(provider);
        IDbContextFactory<CentralDbContext> contexts = server.Get<IDbContextFactory<CentralDbContext>>();
        await using (CentralDbContext db = await contexts.CreateDbContextAsync())
        {
            await db.Database.ExecuteSqlRawAsync("DROP TABLE api_keys");
            if (from < 4)
            {
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE users DROP COLUMN \"Language\"");
            }

            if (from < 3)
            {
                await db.Database.ExecuteSqlRawAsync("DROP TABLE user_photos");
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE users DROP COLUMN \"PhotoVersion\"");
            }

            if (from < 2)
            {
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE users DROP COLUMN \"EmailVerified\"");
            }

            string value = from.ToString(CultureInfo.InvariantCulture);
            await db.State.Where(s => s.Key == DatabaseInitializer.SchemaKey).ExecuteUpdateAsync(u => u.SetProperty(s => s.Value, value));
        }

        await server.Get<DatabaseInitializer>().InitializeAsync();
        await server.Get<DatabaseInitializer>().InitializeAsync();
        UserService users = server.Get<UserService>();
        UserInfo user = Assert.Single(await users.ListAsync());
        Assert.Null(user.EmailVerified);
        Assert.Null(user.PhotoVersion);
        Assert.Null(user.Language);
        await users.SetLanguageAsync(user.Id, "nl");
        Assert.Equal("nl", (await users.GetAsync(user.Id))!.Language);

        // The upgraded table works like a new one, also when the account goes.
        UserInfo other = await users.CreateAsync("other@example.org", "Other", CentralFactory.AdminPassword, UserRoles.Viewer, "test");
        await users.SetOwnPhotoAsync(other.Id, PhotoTests.Jpeg());
        Assert.NotNull(await users.GetPhotoAsync(other.Id));
        ApiKeyService keys = server.Get<ApiKeyService>();
        NewApiKey key = await keys.CreateAsync(other.Id, "Key", true, 30);
        Assert.Equal(other.Id, (await keys.AuthenticateAsync(key.Key))!.User.Id);
        await users.DeleteAsync(other.Id, "test");
        await using CentralDbContext after = await contexts.CreateDbContextAsync();
        Assert.False(await after.UserPhotos.AnyAsync());
        Assert.False(await after.ApiKeys.AnyAsync());
    }
}

public sealed class SessionTests
{
    private static string? CookieOf(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies)
            ? cookies.FirstOrDefault(c => c.StartsWith("pfc_central=", StringComparison.Ordinal))?.Split(';')[0]
            : null;

    private static async Task<HttpStatusCode> WithCookieAsync(CentralFactory server, string cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("Cookie", cookie);
        using HttpResponseMessage response = await server.Browser().SendAsync(request);
        return response.StatusCode;
    }

    [Theory]
    [InlineData(false, 24)]
    [InlineData(true, 12)]
    public async Task An_open_circuit_ends_with_the_session(bool viaProvider, int hours)
    {
        await using var server = new CentralFactory();
        UserService users = server.Get<UserService>();
        SessionRegistry sessions = server.Get<SessionRegistry>();
        ClaimsPrincipal principal = CentralClaims.PrincipalFor(Assert.Single(await users.ListAsync()), server.Clock.GetUtcNow(), viaProvider);

        server.Clock.Advance(TimeSpan.FromHours(hours) - TimeSpan.FromSeconds(1));
        Assert.True(await CentralClaims.IsStillValidAsync(principal, users, sessions));
        server.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(await CentralClaims.IsStillValidAsync(principal, users, sessions));
    }

    [Fact]
    public async Task Use_slides_the_cookie_but_not_past_a_day()
    {
        await using var server = new CentralFactory();
        HttpClient browser = server.Browser();
        using HttpResponseMessage signedIn = await CentralFactory.SignInAsync(browser);
        for (int i = 0; i < 3; i++)
        {
            server.Clock.Advance(TimeSpan.FromHours(7));
            using HttpResponseMessage used = await browser.GetAsync("/");
            Assert.Equal(HttpStatusCode.OK, used.StatusCode);
        }

        server.Clock.Advance(TimeSpan.FromHours(4));
        using HttpResponseMessage over = await browser.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, over.StatusCode);
    }

    [Fact]
    public async Task Sign_out_ends_every_holder_of_that_sign_in_and_no_other()
    {
        await using var server = new CentralFactory();
        HttpClient browser = server.Browser();
        using HttpResponseMessage signedIn = await CentralFactory.SignInAsync(browser);
        string cookie = CookieOf(signedIn)!;
        using HttpResponseMessage other = await CentralFactory.SignInAsync(server.Browser());
        Assert.Equal(HttpStatusCode.OK, await WithCookieAsync(server, cookie));

        using HttpResponseMessage signedOut = await CentralFactory.SubmitAsync(browser, "/", "/logout", []);
        Assert.Equal(HttpStatusCode.Redirect, await WithCookieAsync(server, cookie));
        Assert.Equal(HttpStatusCode.OK, await WithCookieAsync(server, CookieOf(other)!));
    }
}

public sealed class RequestLimitTests
{
    [Theory]
    [InlineData("/account/login")]
    [InlineData("/account/setup")]
    [InlineData("/logout")]
    public async Task A_large_post_is_refused(string url)
    {
        await using var server = new CentralFactory();
        using var content = new ByteArrayContent(new byte[70 * 1024]);
        content.Headers.ContentType = new("application/x-www-form-urlencoded");
        using HttpResponseMessage response = await server.Browser().PostAsync(url, content);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Sign_out_posts_are_rate_limited()
    {
        await using var server = new CentralFactory();
        HttpClient browser = server.Browser();
        for (int i = 0; i < 11; i++)
        {
            using var content = new FormUrlEncodedContent([]);
            using HttpResponseMessage response = await browser.PostAsync("/logout", content);
            Assert.Equal(i < 10 ? HttpStatusCode.Redirect : HttpStatusCode.TooManyRequests, response.StatusCode);
        }
    }

    [Fact]
    public async Task An_ipv6_network_counts_as_one_client()
    {
        await using var server = new CentralFactory(filter: new AddressFromHeader());
        HttpClient client = server.Browser();
        async Task<HttpStatusCode> From(string address)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/logout") { Content = new FormUrlEncodedContent([]) };
            request.Headers.Add(AddressFromHeader.Header, address);
            using HttpResponseMessage response = await client.SendAsync(request);
            return response.StatusCode;
        }

        for (int i = 1; i <= 10; i++)
        {
            Assert.Equal(HttpStatusCode.Redirect, await From($"2001:db8:0:1::{i:x}"));
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await From("2001:db8:0:1:ffff::1"));
        Assert.Equal(HttpStatusCode.Redirect, await From("2001:db8:0:2::1"));
        Assert.Equal(HttpStatusCode.Redirect, await From("::ffff:192.0.2.1"));
    }

    private sealed class AddressFromHeader : IStartupFilter
    {
        public const string Header = "X-Test-Address";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, rest) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(context.Request.Headers[Header].FirstOrDefault() ?? "192.0.2.200");
                return rest(context);
            });
            next(app);
        };
    }
}

public sealed class StoreLimitTests
{
    [Theory]
    [MemberData(nameof(AccountTests.AllProviders), MemberType = typeof(AccountTests))]
    public async Task A_page_of_changes_is_limited_in_bytes(string provider)
    {
        await using var server = new CentralFactory(provider);
        LibraryStore store = server.Get<LibraryStore>();
        for (int i = 0; i < 12; i++)
        {
            var service = new ServicePayload { Name = "S" + i, Date = new DateOnly(2027, 1, 3), Notes = new string('x', 1_000_000) };
            await store.UpsertAsync(ItemKinds.Service, null, service, null, "test");
        }

        ChangesResponse first = await store.GetChangesAsync(0, 500);
        Assert.Equal((8, true, first.Items[^1].Revision), (first.Items.Count, first.HasMore, first.NextCursor));
        ChangesResponse rest = await store.GetChangesAsync(first.NextCursor, 500);
        Assert.Equal((4, false, 12L), (rest.Items.Count, rest.HasMore, rest.NextCursor));
        ChangesResponse counted = await store.GetChangesAsync(0, 3);
        Assert.Equal((3, true), (counted.Items.Count, counted.HasMore));
    }

    [Theory]
    [MemberData(nameof(AccountTests.AllProviders), MemberType = typeof(AccountTests))]
    public async Task A_translation_id_is_used_once(string provider)
    {
        await using var server = new CentralFactory(provider);
        LibraryStore store = server.Get<LibraryStore>();
        string hash = await server.StoreBlobAsync([1]);
        var bible = new BiblePayload("TST", "Test translation", "en", null, 1);
        Guid id = (await store.UpsertAsync(ItemKinds.Bible, null, bible, hash, "test")).Item!.Id;

        CentralException refused = await Assert.ThrowsAsync<CentralException>(
            () => store.UpsertAsync(ItemKinds.Bible, null, bible with { TranslationId = "tst", Name = "Other" }, hash, "test"));
        Assert.Equal(ErrorCodes.InvalidPayload, refused.Code);
        Assert.Equal(UpsertStatus.Saved, (await store.UpsertAsync(ItemKinds.Bible, id, bible with { Name = "Renamed" }, hash, "test")).Status);
        await store.DeleteAsync(id, "test");
        hash = await server.StoreBlobAsync([2]);
        Assert.Equal(UpsertStatus.Saved, (await store.UpsertAsync(ItemKinds.Bible, null, bible, hash, "test")).Status);
    }

    [Fact]
    public async Task An_upload_replaces_a_damaged_file()
    {
        await using var server = new CentralFactory();
        byte[] content = [1, 2, 3, 4, 5];
        string hash = await server.StoreBlobAsync(content);
        string path = Path.Combine(server.DataDirectory, "blobs", hash[..2], hash[2..4], hash);
        await File.WriteAllBytesAsync(path, [1, 2]);

        await server.StoreBlobAsync(content);
        Assert.Equal(content, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task Unused_uploads_are_removed_while_the_server_runs()
    {
        await using var server = new CentralFactory();
        Assert.Contains(server.Services.GetServices<IHostedService>(), s => s is BlobCleanupService);
        BlobStore blobs = server.Get<BlobStore>();
        string orphan = await server.StoreBlobAsync([3]);
        server.Clock.Advance(TimeSpan.FromDays(2));

        var timers = new ManualTimers();
        using var cleanup = new BlobCleanupService(blobs, timers, NullLogger<BlobCleanupService>.Instance);
        await cleanup.StartAsync(CancellationToken.None);
        Assert.Equal(TimeSpan.FromHours(6), await timers.Period.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.NotNull(await blobs.GetAsync(orphan));
        timers.Fire();
        for (int i = 0; i < 200 && await blobs.GetAsync(orphan) is not null; i++)
        {
            await Task.Delay(50);
        }

        Assert.Null(await blobs.GetAsync(orphan));
        await cleanup.StopAsync(CancellationToken.None);
    }

    private sealed class ManualTimers : TimeProvider
    {
        private Action? _fire;

        public TaskCompletionSource<TimeSpan> Period { get; } = new();

        public void Fire() => _fire!();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _fire = () => callback(state);
            Period.TrySetResult(period);
            return new Silent();
        }

        private sealed class Silent : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
