// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Claims;
using Pfc.Central.Auth;
using Pfc.Central.Persistence;
using Pfc.Central.Services;

namespace Pfc.Central.Tests;

public sealed class ExternalSignInTests
{
    private const string Issuer = "https://id.example.org/";

    public static TheoryData<string> AllProviders => Providers.All;

    private static Dictionary<string, string?> NoBootstrap => new()
    {
        ["Central:Bootstrap:AdminEmail"] = null,
        ["Central:Bootstrap:AdminPassword"] = null,
    };

    private static OidcOptions Options(bool map = true, bool? sync = null, bool requireVerified = true, params string[] defaults)
    {
        var options = new OidcOptions { Enabled = true, SyncRolesOnSignIn = sync, RequireVerifiedEmail = requireVerified };
        if (map)
        {
            options.RoleMap["pfc-admins"] = "Admin";
            options.RoleMap["Pfc-Editors"] = "LibraryEditor";
            options.RoleMap["pfc-team"] = "LibraryEditor,ServicePlanner";
        }

        foreach (string role in defaults)
        {
            options.DefaultRoles.Add(role);
        }

        return options;
    }

    private static List<Claim> Claims(string subject, string? email, bool? verified = true, params string[] groups)
    {
        List<Claim> claims = [new("sub", subject), new("name", "Person " + subject), .. groups.Select(g => new Claim("groups", g))];
        if (email is not null)
        {
            claims.Add(new Claim("email", email));
        }

        if (verified is { } value)
        {
            claims.Add(new Claim("email_verified", value ? "True" : "False"));
        }

        return claims;
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task A_new_person_gets_an_account_with_the_mapped_roles_and_is_found_again(string provider)
    {
        await using var server = new CentralFactory(provider);
        ExternalSignIn signIn = server.Get<ExternalSignIn>();

        ExternalSignInResult first = await signIn.ResolveAsync(Claims("s1", " New@Example.org", true, "PFC-EDITORS", "other"), Issuer, Options());
        Assert.Equal(ExternalSignInStatus.Success, first.Status);
        Assert.Equal(("new@example.org", "Person s1", UserRoles.LibraryEditor), (first.User!.Email, first.User.DisplayName, first.User.Roles));
        Assert.Equal((false, true), (first.User.HasPassword, first.User.IsExternal));

        // Found by subject, also when the address is gone; the roles follow the provider.
        ExternalSignInResult again = await signIn.ResolveAsync(Claims("s1", null, null, "pfc-team"), Issuer, Options());
        Assert.Equal(first.User.Id, again.User!.Id);
        Assert.Equal(UserRoles.LibraryEditor | UserRoles.ServicePlanner, again.User.Roles);

        ExternalSignInResult none = await signIn.ResolveAsync(Claims("s1", null, null), Issuer, Options());
        Assert.Equal(UserRoles.None, none.User!.Roles);

        // No password works, and none can be set.
        UserService users = server.Get<UserService>();
        Assert.Equal(SignInStatus.Failed, (await users.VerifySignInAsync("new@example.org", string.Empty)).Status);
        await Assert.ThrowsAsync<CentralException>(() => users.SetPasswordAsync(first.User.Id, "long-enough-password", "test"));
        Assert.Contains((await server.Get<AuditLog>().ListAsync()).Items, a => a.Action == "created by sign-in" && a.ItemName == "new@example.org");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Without_syncing_the_roles_are_managed_here(bool map, bool sync)
    {
        await using var server = new CentralFactory();
        ExternalSignIn signIn = server.Get<ExternalSignIn>();
        OidcOptions options = Options(map, sync);
        UserInfo person = (await signIn.ResolveAsync(Claims("s1", "p@example.org", true, "pfc-admins"), Issuer, options)).User!;
        await server.Get<UserService>().UpdateAsync(person.Id, "Renamed", UserRoles.ServicePlanner, false, "test");
        UserInfo after = (await signIn.ResolveAsync(Claims("s1", "p@example.org", true, "pfc-editors"), Issuer, options)).User!;
        Assert.Equal((UserRoles.ServicePlanner, "Renamed"), (after.Roles, after.DisplayName));
    }

    [Fact]
    public async Task Default_roles_are_for_people_the_map_gives_nothing()
    {
        await using var server = new CentralFactory();
        ExternalSignIn signIn = server.Get<ExternalSignIn>();
        OidcOptions options = Options(defaults: "Viewer");
        Assert.Equal(UserRoles.Viewer, (await signIn.ResolveAsync(Claims("s1", "a@example.org"), Issuer, options)).User!.Roles);
        Assert.Equal(UserRoles.LibraryEditor, (await signIn.ResolveAsync(Claims("s2", "b@example.org", true, "pfc-editors"), Issuer, options)).User!.Roles);
        Assert.Equal(UserRoles.None, (await signIn.ResolveAsync(Claims("s3", "c@example.org"), Issuer, Options())).User!.Roles);
    }

    [Fact]
    public async Task Refusals()
    {
        await using var server = new CentralFactory();
        ExternalSignIn signIn = server.Get<ExternalSignIn>();
        async Task<ExternalSignInStatus> Try(List<Claim> claims, OidcOptions? options = null) =>
            (await signIn.ResolveAsync(claims, Issuer, options ?? Options())).Status;

        Assert.Equal(ExternalSignInStatus.NoSubject, await Try([new("email", "a@example.org")]));
        Assert.Equal(ExternalSignInStatus.NoEmail, await Try(Claims("s1", null)));
        Assert.Equal(ExternalSignInStatus.NoEmail, await Try(Claims("s1", "not-an-address")));
        Assert.Equal(ExternalSignInStatus.EmailNotVerified, await Try(Claims("s1", "a@example.org", false)));
        Assert.Equal(ExternalSignInStatus.EmailNotVerified, await Try([.. Claims("s1", "a@example.org"), new("email_verified", "false")]));
        Assert.Single(await server.Get<UserService>().ListAsync());
        Assert.Equal(ExternalSignInStatus.Success, await Try(Claims("s1", "a@example.org", false), Options(requireVerified: false)));
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task An_existing_account_is_linked_only_by_a_verified_address(string provider)
    {
        await using var server = new CentralFactory(provider);
        ExternalSignIn signIn = server.Get<ExternalSignIn>();
        UserService users = server.Get<UserService>();
        UserInfo local = await users.CreateAsync("local@example.org", "Local", "long-enough-password", UserRoles.Viewer, "test");

        // No claim is not the same as verified.
        ExternalSignInResult unknown = await signIn.ResolveAsync(Claims("s1", "local@example.org", null), Issuer, Options());
        Assert.Equal(ExternalSignInStatus.Conflict, unknown.Status);
        Assert.False((await users.GetAsync(local.Id))!.IsExternal);

        ExternalSignInResult linked = await signIn.ResolveAsync(Claims("s1", "LOCAL@example.org", true, "pfc-editors"), Issuer, Options());
        Assert.Equal((local.Id, UserRoles.LibraryEditor, true, true), (linked.User!.Id, linked.User.Roles, linked.User.HasPassword, linked.User.IsExternal));
        Assert.Contains((await server.Get<AuditLog>().ListAsync()).Items, a => a.Action == "linked to the identity provider");

        // Another person of the same provider with this address is refused; a new provider may take the link over.
        Assert.Equal(ExternalSignInStatus.Conflict, (await signIn.ResolveAsync(Claims("s2", "local@example.org"), Issuer, Options())).Status);
        ExternalSignInResult moved = await signIn.ResolveAsync(Claims("x9", "local@example.org"), "https://login.example.org/v2", Options());
        Assert.Equal(local.Id, moved.User!.Id);
    }

    [Fact]
    public async Task Linking_without_a_verified_claim_needs_the_setting()
    {
        await using var server = new CentralFactory();
        ExternalSignInResult result = await server.Get<ExternalSignIn>().ResolveAsync(
            Claims("s1", CentralFactory.AdminEmail, null, "pfc-admins"), Issuer, Options(requireVerified: false));
        Assert.Equal((ExternalSignInStatus.Success, UserRoles.Admin), (result.Status, result.User!.Roles));
    }

    [Fact]
    public async Task A_disabled_account_is_refused_and_not_changed()
    {
        await using var server = new CentralFactory();
        ExternalSignIn signIn = server.Get<ExternalSignIn>();
        UserService users = server.Get<UserService>();
        UserInfo person = (await signIn.ResolveAsync(Claims("s1", "p@example.org"), Issuer, Options())).User!;
        await users.UpdateAsync(person.Id, "P", UserRoles.Viewer, disabled: true, "test");
        Assert.Equal(ExternalSignInStatus.Disabled, (await signIn.ResolveAsync(Claims("s1", "p@example.org", true, "pfc-admins"), Issuer, Options())).Status);
        Assert.Equal(UserRoles.Viewer, (await users.GetAsync(person.Id))!.Roles);
        await users.CreateAsync("off@example.org", "Off", "long-enough-password", UserRoles.Viewer, "test");
        UserInfo off = (await users.ListAsync()).Single(u => u.Email == "off@example.org");
        await users.UpdateAsync(off.Id, "Off", UserRoles.Viewer, disabled: true, "test");
        Assert.Equal(ExternalSignInStatus.Disabled, (await signIn.ResolveAsync(Claims("s2", "off@example.org"), Issuer, Options())).Status);
        Assert.False((await users.GetAsync(off.Id))!.IsExternal);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task The_first_administrator_comes_only_through_a_mapping(string provider)
    {
        await using var server = new CentralFactory(provider, NoBootstrap);
        ExternalSignIn signIn = server.Get<ExternalSignIn>();
        UserService users = server.Get<UserService>();

        UserInfo first = (await signIn.ResolveAsync(Claims("s1", "a@example.org"), Issuer, Options(map: false))).User!;
        Assert.Equal(UserRoles.None, first.Roles);
        Assert.False(await users.HasAdminAsync());

        // Somebody came in without a role: the setup code still works.
        string code = System.Text.RegularExpressions.Regex.Match(
            server.Log.Single(l => l.Contains("setup code", StringComparison.Ordinal)), "[2-9A-Z]{4}-[2-9A-Z]{4}-[2-9A-Z]{4}").Value;
        await Assert.ThrowsAsync<CentralException>(() => users.CompleteSetupAsync(code, "a@example.org", "A", "long-enough-password"));

        UserInfo admin = (await signIn.ResolveAsync(Claims("s2", "b@example.org", true, "pfc-admins"), Issuer, Options())).User!;
        Assert.Equal(UserRoles.Admin, admin.Roles);
        Assert.Null(await users.CompleteSetupAsync(code, "c@example.org", "C", "long-enough-password"));
    }

    [Fact]
    public async Task The_setup_code_makes_an_administrator_when_nobody_maps_to_one()
    {
        await using var server = new CentralFactory(settings: NoBootstrap);
        UserService users = server.Get<UserService>();
        await server.Get<ExternalSignIn>().ResolveAsync(Claims("s1", "a@example.org"), Issuer, Options(defaults: "Viewer"));
        string code = System.Text.RegularExpressions.Regex.Match(
            server.Log.Single(l => l.Contains("setup code", StringComparison.Ordinal)), "[2-9A-Z]{4}-[2-9A-Z]{4}-[2-9A-Z]{4}").Value;
        UserInfo? admin = await users.CompleteSetupAsync(code, "admin@example.org", "Admin", "long-enough-password");
        Assert.Equal(UserRoles.Admin, admin!.Roles);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task A_role_sync_keeps_the_last_administrator(string provider)
    {
        await using var server = new CentralFactory(provider, NoBootstrap);
        ExternalSignIn signIn = server.Get<ExternalSignIn>();
        UserInfo admin = (await signIn.ResolveAsync(Claims("s1", "a@example.org", true, "pfc-admins"), Issuer, Options())).User!;

        UserInfo after = (await signIn.ResolveAsync(Claims("s1", "a@example.org", true, "pfc-editors"), Issuer, Options())).User!;
        Assert.Equal(UserRoles.Admin | UserRoles.LibraryEditor, after.Roles);
        Assert.Contains((await server.Get<AuditLog>().ListAsync()).Items, a => a.Action.StartsWith("warning:", StringComparison.Ordinal));
        Assert.Contains(server.Log, l => l.StartsWith("Warning:", StringComparison.Ordinal) && l.Contains("last one", StringComparison.Ordinal));

        await server.Get<UserService>().CreateAsync("second@example.org", "Second", "long-enough-password", UserRoles.Admin, "test");
        UserInfo demoted = (await signIn.ResolveAsync(Claims("s1", "a@example.org", true, "pfc-editors"), Issuer, Options())).User!;
        Assert.Equal((admin.Id, UserRoles.LibraryEditor), (demoted.Id, demoted.Roles));
    }
}
