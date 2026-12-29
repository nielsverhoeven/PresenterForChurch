// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Pfc.Central.Api;
using Pfc.Central.Contracts;
using Pfc.Central.Services;

namespace Pfc.Central.Auth;

/// <summary><c>Authorization: Bearer pfc_...</c> of the library API: a personal API key, with the roles its owner has now.</summary>
internal sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, ApiKeyService keys)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiKey";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        ApiKeyOwner? owner = await keys.AuthenticateAsync(header["Bearer ".Length..].Trim(), Context.RequestAborted);
        if (owner is null)
        {
            return AuthenticateResult.Fail("Unknown or expired API key.");
        }

        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, owner.User.Id.ToString()),
                new Claim(ClaimTypes.Name, owner.User.Email),
                new Claim(ClaimTypes.GivenName, owner.User.DisplayName),
                new Claim(CentralClaims.ApiKeyName, owner.Key.Name),
                new Claim(CentralClaims.CanWrite, owner.Key.CanWrite ? "true" : "false"),
            ],
            SchemeName);
        if (owner.Key.ExpiresAt is { } end)
        {
            identity.AddClaim(new Claim(CentralClaims.ValidUntil, end.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));
        }

        identity.AddClaims(RolePermissions.Names(owner.User.Roles).Select(role => new Claim(ClaimTypes.Role, role)));
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer";
        return ApiResults.Error(StatusCodes.Status401Unauthorized, ErrorCodes.Unauthorized,
            "A valid API key is required. Make one in the web pages under API keys.").ExecuteAsync(Context);
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        ApiResults.Error(StatusCodes.Status403Forbidden, ErrorCodes.Forbidden,
            "This API key may not do that: it is read only, or its owner does not have the role for it.").ExecuteAsync(Context);
}
