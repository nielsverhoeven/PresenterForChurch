// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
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
    /// <summary>May change the settings of the church, such as the preferred language.</summary>
    public const string ManageSettings = nameof(ManageSettings);
    public const string Device = nameof(Device);
    public const string DeviceWrite = nameof(DeviceWrite);

    /// <summary>Name of the policy that gives <paramref name="right"/> to an API key: its owner has the role and, for changes, the key may write.</summary>
    public static string ForApiKey(string right) => "ApiKey:" + right;
}

/// <summary>Claims of people and devices.</summary>
public static class CentralClaims
{
    public const string Stamp = "pfc_stamp";
    public const string DeviceId = "device_id";
    public const string CanWrite = "can_write";
    public const string ApiKeyName = "api_key";

    /// <summary>Present when this sign-in came through the identity provider; sign-out then ends that session too.</summary>
    public const string ViaProvider = "pfc_sso";

    /// <summary>Random per sign-in; sign-out revokes it.</summary>
    public const string SessionId = "pfc_sid";

    /// <summary>Absolute end of the sign-in (Unix seconds).</summary>
    public const string ValidUntil = "pfc_until";

    /// <summary>Unused this long, the cookie of a password sign-in ends.</summary>
    public static readonly TimeSpan IdleLifetime = TimeSpan.FromHours(12);

    /// <summary>A password sign-in ends after this, however much it is used.</summary>
    public static readonly TimeSpan LocalMaximum = TimeSpan.FromHours(24);

    /// <summary>A sign-in through the identity provider lasts exactly this long.</summary>
    public static readonly TimeSpan ProviderLifetime = TimeSpan.FromHours(12);

    /// <summary>The principal of a signed-in person. <c>Identity.Name</c> is the e-mail address (the actor in the audit trail).</summary>
    /// <remarks>With <paramref name="session"/> the new principal continues that sign-in instead of starting one.</remarks>
    public static ClaimsPrincipal PrincipalFor(UserInfo user, DateTimeOffset now, bool viaProvider = false, ClaimsPrincipal? session = null)
    {
        ArgumentNullException.ThrowIfNull(user);
        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.Email),
                new Claim(ClaimTypes.GivenName, user.DisplayName),
                new Claim(Stamp, user.Stamp),
                new Claim(SessionId, session?.FindFirstValue(SessionId) ?? Guid.NewGuid().ToString("N")),
                new Claim(ValidUntil, session?.FindFirstValue(ValidUntil)
                    ?? (now + (viaProvider ? ProviderLifetime : LocalMaximum)).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme);
        identity.AddClaims(RolePermissions.Names(user.Roles).Select(role => new Claim(ClaimTypes.Role, role)));
        if (viaProvider)
        {
            identity.AddClaim(new Claim(ViaProvider, "true"));
        }

        return new ClaimsPrincipal(identity);
    }

    /// <summary>
    /// True while the sign-in is not over (<see cref="SessionRegistry"/>) and the account exists, is enabled and has the same roles
    /// and password as at sign-in.
    /// </summary>
    public static async Task<bool> IsStillValidAsync(
        ClaimsPrincipal principal, UserService users, SessionRegistry sessions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(sessions);
        if (sessions.IsOver(principal) || !Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out Guid id))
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
            .AddScheme<AuthenticationSchemeOptions, DeviceAuthenticationHandler>(DeviceAuthenticationHandler.SchemeName, null)
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationHandler.SchemeName, null);
        services.AddSingleton<ExternalSignIn>();
        services.AddSingleton<SessionRegistry>();
        services.AddOidcSignIn(authentication, configuration);

        services.AddOptions<CookieAuthenticationOptions>(Cookies)
            .Configure<IOptions<CentralOptions>>((cookie, central) =>
            {
                cookie.Cookie.Name = "pfc_central";
                cookie.Cookie.HttpOnly = true;
                cookie.Cookie.SameSite = SameSiteMode.Lax;
                cookie.Cookie.SecurePolicy = central.Value.AllowInsecureHttp ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
                cookie.ExpireTimeSpan = CentralClaims.IdleLifetime;
                cookie.SlidingExpiration = true;
                cookie.LoginPath = "/login";
                cookie.LogoutPath = "/logout";
                cookie.AccessDeniedPath = "/no-access";
                cookie.Events.OnValidatePrincipal = async context =>
                {
                    UserService users = context.HttpContext.RequestServices.GetRequiredService<UserService>();
                    SessionRegistry sessions = context.HttpContext.RequestServices.GetRequiredService<SessionRegistry>();
                    if (context.Principal is null
                        || !await CentralClaims.IsStillValidAsync(context.Principal, users, sessions, context.HttpContext.RequestAborted))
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

        // The API reaches the library and the services only: no accounts, devices, keys or audit trail.
        foreach (string right in new[] { Policies.LibraryRead, Policies.LibraryWrite, Policies.ServicesWrite })
        {
            authorization.AddPolicy(Policies.ForApiKey(right), p =>
            {
                p.AddAuthenticationSchemes(ApiKeyAuthenticationHandler.SchemeName).RequireRole(RolePermissions.Names(RolePermissions.Table[right]));
                if (right != Policies.LibraryRead)
                {
                    p.RequireClaim(CentralClaims.CanWrite, "true");
                }
            });
        }

        services.AddCascadingAuthenticationState();
        services.AddScoped<AuthenticationStateProvider, RevalidatingUserStateProvider>();
        return services;
    }

    /// <summary>An open Blazor circuit has no requests: check its account again every minute.</summary>
    private sealed class RevalidatingUserStateProvider(ILoggerFactory loggers, UserService users, SessionRegistry sessions)
        : RevalidatingServerAuthenticationStateProvider(loggers)
    {
        protected override TimeSpan RevalidationInterval => TimeSpan.FromMinutes(1);

        protected override Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken) =>
            CentralClaims.IsStillValidAsync(authenticationState.User, users, sessions, cancellationToken);
    }
}
