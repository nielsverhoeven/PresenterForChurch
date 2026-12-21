// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Pfc.Central.Auth;
using Pfc.Central.Services;

namespace Pfc.Central.Web;

/// <summary>The form posts of signing in, signing out and first-run setup. Cookies can only be set outside a Blazor circuit.</summary>
internal static class AccountEndpoints
{
    public const string SignInRateLimit = "login";

    public static void MapAccountEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/account/login", LoginAsync).AllowAnonymous().RequireRateLimiting(SignInRateLimit);
        endpoints.MapPost("/account/setup", SetupAsync).AllowAnonymous().RequireRateLimiting(SignInRateLimit);
        endpoints.MapPost("/logout", LogoutAsync).AllowAnonymous();
    }

    private static async Task<IResult> LoginAsync(HttpContext context, IAntiforgery antiforgery, UserService users)
    {
        IFormCollection? form = await ReadFormAsync(context, antiforgery);
        if (form is null)
        {
            return Results.LocalRedirect("/login?error=expired");
        }

        string returnUrl = form["returnUrl"].ToString();
        SignInOutcome outcome = await users.VerifySignInAsync(form["email"].ToString(), form["password"].ToString(), context.RequestAborted);
        if (outcome.User is null)
        {
            // The same answer for every reason, so that nothing tells which addresses exist.
            return Results.LocalRedirect(IsLocal(returnUrl) ? "/login?error=1&ReturnUrl=" + Uri.EscapeDataString(returnUrl) : "/login?error=1");
        }

        await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, CentralClaims.PrincipalFor(outcome.User));
        return Results.LocalRedirect(IsLocal(returnUrl) ? returnUrl : "/");
    }

    private static async Task<IResult> SetupAsync(HttpContext context, IAntiforgery antiforgery, UserService users)
    {
        IFormCollection? form = await ReadFormAsync(context, antiforgery);
        if (form is null)
        {
            return Results.LocalRedirect("/setup?error=expired");
        }

        try
        {
            UserInfo? user = await users.CompleteSetupAsync(
                form["code"].ToString(), form["email"].ToString(), form["displayName"].ToString(), form["password"].ToString(), context.RequestAborted);
            if (user is null)
            {
                return Results.LocalRedirect("/setup?error=code");
            }

            await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, CentralClaims.PrincipalFor(user));
            return Results.LocalRedirect("/");
        }
        catch (CentralException ex)
        {
            return Results.LocalRedirect("/setup?error=input&message=" + Uri.EscapeDataString(ex.Message));
        }
    }

    private static async Task<IResult> LogoutAsync(HttpContext context, IAntiforgery antiforgery)
    {
        if (await ReadFormAsync(context, antiforgery) is null)
        {
            return Results.LocalRedirect("/");
        }

        await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Results.LocalRedirect("/login");
    }

    private static async Task<IFormCollection?> ReadFormAsync(HttpContext context, IAntiforgery antiforgery)
    {
        if (!context.Request.HasFormContentType)
        {
            return null;
        }

        try
        {
            await antiforgery.ValidateRequestAsync(context);
            return await context.Request.ReadFormAsync(context.RequestAborted);
        }
        catch (Exception ex) when (ex is AntiforgeryValidationException or InvalidDataException or BadHttpRequestException)
        {
            return null;
        }
    }

    // A path on this server only: no scheme, no "//host" and no backslash tricks.
    private static bool IsLocal(string url) =>
        url.Length > 0 && url[0] == '/' && (url.Length == 1 || (url[1] != '/' && url[1] != '\\')) && !url.Any(char.IsControl);
}
