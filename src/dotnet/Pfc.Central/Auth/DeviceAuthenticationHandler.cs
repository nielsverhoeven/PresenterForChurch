// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Pfc.Central.Api;
using Pfc.Central.Contracts;
using Pfc.Central.Services;

namespace Pfc.Central.Auth;

/// <summary><c>Authorization: Bearer &lt;device token&gt;</c> of the sync API.</summary>
internal sealed class DeviceAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, DeviceService devices)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Device";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        DeviceInfo? device = await devices.AuthenticateAsync(header["Bearer ".Length..].Trim(), Context.RequestAborted);
        if (device is null)
        {
            return AuthenticateResult.Fail("Unknown or revoked device token.");
        }

        var identity = new ClaimsIdentity(
            [
                new Claim(CentralClaims.DeviceId, device.Id),
                new Claim(ClaimTypes.Name, device.Name),
                new Claim(CentralClaims.CanWrite, device.CanWrite ? "true" : "false"),
            ],
            SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer";
        return ApiResults.Error(StatusCodes.Status401Unauthorized, ErrorCodes.Unauthorized, "A valid device token is required.").ExecuteAsync(Context);
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        ApiResults.Error(StatusCodes.Status403Forbidden, ErrorCodes.Forbidden, "This device may not do that.").ExecuteAsync(Context);
}
