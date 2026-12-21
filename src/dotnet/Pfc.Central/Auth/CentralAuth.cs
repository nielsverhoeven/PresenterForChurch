// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.Extensions.Options;
using Pfc.Central.Persistence;
using Pfc.Central.Services;

namespace Pfc.Central.Auth;

/// <summary>Names of the authorization policies.</summary>
public static class Policies
{

    /// <summary>May read the library and the services (every signed-in person).</summary>
    public const string LibraryRead = nameof(LibraryRead);

    /// <summary>May change songs, Bibles, themes and media.</summary>
    public const string LibraryWrite = nameof(LibraryWrite);

    /// <summary>May create and change services.</summary>
    public const string ServicesWrite = nameof(ServicesWrite);

    /// <summary>May enrol and revoke devices.</summary>
    public const string ManageDevices = nameof(ManageDevices);

    /// <summary>May manage accounts and their roles.</summary>
    public const string ManageUsers = nameof(ManageUsers);

    /// <summary>May read the audit trail.</summary>
    public const string ViewAudit = nameof(ViewAudit);
    public const string Device = nameof(Device);
    public const string DeviceWrite = nameof(DeviceWrite);
}

/// <summary>Claims of people and devices.</summary>
public static class CentralClaims
{
    public const string Stamp = "pfc_stamp";
    public const string DeviceId = "device_id";
    public const string CanWrite = "can_write";

    /// <summary>Present when this sign-in came through the identity provider; sign-out then ends that session too.</summary>
    public const string ViaProvider = "pfc_sso";

    /// <summary>The principal of a signed-in person. <c>Identity.Name</c> is the e-mail address (the actor in the audit trail).</summary>
    public static ClaimsPrincipal PrincipalFor(UserInfo user, bool viaProvider = false)
    {
        ArgumentNullException.ThrowIfNull(user);
        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.Email),
                new Claim(ClaimTypes.GivenName, user.DisplayName),
                new Claim(Stamp, user.Stamp),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme);
        identity.AddClaims(RolePermissions.Names(user.Roles).Select(role => new Claim(ClaimTypes.Role, role)));
        if (viaProvider)
        {
            identity.AddClaim(new Claim(ViaProvider, "true"));
        }

        return new ClaimsPrincipal(identity);
    }

    /// <summary>True while the account exists, is enabled and has the same roles and password as at sign-in.</summary>
    public static async Task<bool> IsStillValidAsync(ClaimsPrincipal principal, UserService users, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(users);
        if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out Guid id))
        {
            return false;
        }

        UserInfo? user = await users.GetAsync(id, cancellationToken);
        return user is { Disabled: false }
            && RolePermissions.Names(user.Roles).ToHashSet(StringComparer.Ordinal)
                .SetEquals(principal.FindAll(ClaimTypes.Role).Select(c => c.Value))
            && principal.FindFirstValue(Stamp) == user.Stamp;
    }
}

internal static class CentralAuthSetup
{
    public static IServiceCollection AddCentralAuth(this IServiceCollection services, IConfiguration configuration)
    {
        const string Cookies = CookieAuthenticationDefaults.AuthenticationScheme;
        AuthenticationBuilder authentication = services.AddAuthentication(Cookies)
            .AddCookie()
            .AddScheme<AuthenticationSchemeOptions, DeviceAuthenticationHandler>(DeviceAuthenticationHandler.SchemeName, null);
        services.AddSingleton<ExternalSignIn>();
        services.AddOidcSignIn(authentication, configuration);

        services.AddOptions<CookieAuthenticationOptions>(Cookies)
            .Configure<IOptions<CentralOptions>>((cookie, central) =>
            {
                cookie.Cookie.Name = "pfc_central";
                cookie.Cookie.HttpOnly = true;
                cookie.Cookie.SameSite = SameSiteMode.Lax;
                cookie.Cookie.SecurePolicy = central.Value.AllowInsecureHttp ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
                cookie.ExpireTimeSpan = TimeSpan.FromHours(12);
                cookie.SlidingExpiration = true;
                cookie.LoginPath = "/login";
                cookie.LogoutPath = "/logout";
                cookie.AccessDeniedPath = "/no-access";
                cookie.Events.OnValidatePrincipal = async context =>
                {
                    UserService users = context.HttpContext.RequestServices.GetRequiredService<UserService>();
                    if (context.Principal is null || !await CentralClaims.IsStillValidAsync(context.Principal, users, context.HttpContext.RequestAborted))
                    {
                        context.RejectPrincipal();
                        await context.HttpContext.SignOutAsync(Cookies);
                    }
                };
            });

        AuthorizationBuilder authorization = services.AddAuthorizationBuilder()
            .AddPolicy(Policies.Device, p => p.AddAuthenticationSchemes(DeviceAuthenticationHandler.SchemeName)
                .RequireClaim(CentralClaims.DeviceId))
            .AddPolicy(Policies.DeviceWrite, p => p.AddAuthenticationSchemes(DeviceAuthenticationHandler.SchemeName)
                .RequireClaim(CentralClaims.DeviceId)
                .RequireClaim(CentralClaims.CanWrite, "true"));
        foreach ((string policy, UserRoles roles) in RolePermissions.Table)
        {
            authorization.AddPolicy(policy, p => p.AddAuthenticationSchemes(Cookies).RequireRole(RolePermissions.Names(roles)));
        }

        services.AddCascadingAuthenticationState();
        services.AddScoped<AuthenticationStateProvider, RevalidatingUserStateProvider>();
        return services;
    }

    /// <summary>An open Blazor circuit has no requests: check its account again every minute.</summary>
    private sealed class RevalidatingUserStateProvider(ILoggerFactory loggers, UserService users)
        : RevalidatingServerAuthenticationStateProvider(loggers)
    {
        protected override TimeSpan RevalidationInterval => TimeSpan.FromMinutes(1);

        protected override Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken) =>
            CentralClaims.IsStillValidAsync(authenticationState.User, users, cancellationToken);
    }
}
