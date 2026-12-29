// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Pfc.Central.Auth;
using Pfc.Central.Resources;
using Pfc.Central.Services;

namespace Pfc.Central.Web;

/// <summary>Signing in and out, first-run setup and the own password. Cookies can only be set outside a Blazor circuit.</summary>
internal static partial class AccountEndpoints
{
    public const string SignInRateLimit = "login";
    public const string PhotoRateLimit = "photo";

    private const string Cookies = CookieAuthenticationDefaults.AuthenticationScheme;

    public static void MapAccountEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/account/login", LoginAsync).AllowAnonymous().RequireRateLimiting(SignInRateLimit);
        endpoints.MapPost("/account/setup", SetupAsync).AllowAnonymous().RequireRateLimiting(SignInRateLimit);
        endpoints.MapPost("/account/password", ChangePasswordAsync).RequireAuthorization().RequireRateLimiting(SignInRateLimit);
        endpoints.MapPost("/account/language", ChooseLanguageAsync).AllowAnonymous();
        endpoints.MapPost("/settings/language", SetPreferredLanguageAsync).RequireAuthorization(Policies.ManageSettings);
        endpoints.MapPost("/account/photo", SetPhotoAsync).RequireAuthorization().RequireRateLimiting(PhotoRateLimit);
        endpoints.MapPost("/account/photo/remove", RemovePhotoAsync).RequireAuthorization().RequireRateLimiting(PhotoRateLimit);
        endpoints.MapGet("/users/{id:guid}/photo", GetPhotoAsync).RequireAuthorization();

        // Signing in again after a session ended while a form was open comes back here with a GET.
        endpoints.MapGet("/account/password", () => Results.LocalRedirect("/account")).AllowAnonymous();
        endpoints.MapGet("/account/language", () => Results.LocalRedirect("/account")).AllowAnonymous();
        endpoints.MapGet("/account/photo", () => Results.LocalRedirect("/account")).AllowAnonymous();
        endpoints.MapGet("/account/photo/remove", () => Results.LocalRedirect("/account")).AllowAnonymous();
        endpoints.MapGet("/settings/language", () => Results.LocalRedirect("/settings")).AllowAnonymous();
        endpoints.MapPost("/logout", LogoutAsync).AllowAnonymous().RequireRateLimiting(SignInRateLimit);
        if (endpoints.ServiceProvider.GetRequiredService<IOptions<CentralOptions>>().Value.Oidc.Enabled)
        {
            endpoints.MapGet("/login/oidc", ChallengeAsync).AllowAnonymous();
        }
    }

    private static async Task<IResult> LoginAsync(
        HttpContext context, IAntiforgery antiforgery, UserService users, IOptions<CentralOptions> options, TimeProvider time)
    {
        IFormCollection? form = await ReadFormAsync(context, antiforgery);
        if (form is null)
        {
            return Results.LocalRedirect("/login?error=expired");
        }

        string returnUrl = form["returnUrl"].ToString();
        OidcOptions oidc = options.Value.Oidc;
        SignInOutcome outcome = oidc.LocalSignInOpen || oidc.BreakGlassLocalAdmin
            ? await users.VerifySignInAsync(
                form["email"].ToString(), form["password"].ToString(), !oidc.LocalSignInOpen, context.RequestAborted)
            : new SignInOutcome(SignInStatus.Failed);
        if (outcome.User is null)
        {
            // The same answer for every reason, and the same delay for unknown addresses, so nothing tells which addresses exist.
            string back = "/login?error=" + (outcome.Status == SignInStatus.Throttled ? "throttled" : "1") + (oidc.LocalSignInOpen ? string.Empty : "&local=1");
            return Results.LocalRedirect(IsLocal(returnUrl) ? back + "&ReturnUrl=" + Uri.EscapeDataString(returnUrl) : back);
        }

        await context.SignInAsync(Cookies, CentralClaims.PrincipalFor(outcome.User, time.GetUtcNow()));
        return Results.LocalRedirect(IsLocal(returnUrl) ? returnUrl : "/");
    }

    private static async Task<IResult> ChallengeAsync(HttpContext context, ILogger<ExternalSignIn> logger, string? returnUrl)
    {
        try
        {
            await context.ChallengeAsync(OidcSetup.Scheme, new AuthenticationProperties
            {
                RedirectUri = returnUrl is not null && IsLocal(returnUrl) ? returnUrl : "/",
            });
            return Results.Empty;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Most often the provider cannot be reached.
            LogProviderUnavailable(logger, ex);
            return Results.LocalRedirect("/login?error=sso");
        }
    }

    private static async Task<IResult> SetupAsync(
        HttpContext context, IAntiforgery antiforgery, UserService users, LanguageService languages, UiText text, TimeProvider time)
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

            if (LanguageService.IsKnown(form["language"]))
            {
                await languages.SetPreferredAsync(form["language"].ToString(), user.Email, context.RequestAborted);
            }

            await context.SignInAsync(Cookies, CentralClaims.PrincipalFor(user, time.GetUtcNow()));
            return Results.LocalRedirect("/");
        }
        catch (CentralException ex)
        {
            return Results.LocalRedirect("/setup?error=input&message=" + Uri.EscapeDataString(text.Of(ex)));
        }
    }

    /// <summary>The own language: on the account of a signed-in person, and in this browser for the pages before signing in.</summary>
    private static async Task<IResult> ChooseLanguageAsync(HttpContext context, IAntiforgery antiforgery, UserService users)
    {
        IFormCollection? form = await ReadFormAsync(context, antiforgery);
        bool signedIn = Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out Guid id);
        if (form is null)
        {
            return Results.LocalRedirect(signedIn ? "/account?error=expired" : "/login?error=expired");
        }

        // Anything else than a language means: follow the preferred language of the church.
        string? language = LanguageService.IsKnown(form["language"]) ? form["language"].ToString() : null;
        if (signedIn)
        {
            await users.SetLanguageAsync(id, language, context.RequestAborted);
        }

        var cookie = new CookieOptions
        {
            HttpOnly = true,
            IsEssential = true,
            SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax,
            Secure = context.Request.IsHttps,
            MaxAge = TimeSpan.FromDays(365),
        };
        if (language is null)
        {
            context.Response.Cookies.Delete(LanguageService.CookieName, cookie);
        }
        else
        {
            context.Response.Cookies.Append(LanguageService.CookieName, language, cookie);
        }

        string returnUrl = form["returnUrl"].ToString();
        return Results.LocalRedirect(IsLocal(returnUrl) ? returnUrl : "/");
    }

    private static async Task<IResult> SetPreferredLanguageAsync(HttpContext context, IAntiforgery antiforgery, LanguageService languages)
    {
        IFormCollection? form = await ReadFormAsync(context, antiforgery);
        if (form is null || !LanguageService.IsKnown(form["language"]))
        {
            return Results.LocalRedirect("/settings?error=1");
        }

        await languages.SetPreferredAsync(form["language"].ToString(), context.User.Identity!.Name!, context.RequestAborted);
        return Results.LocalRedirect("/settings?changed=1");
    }

    private static async Task<IResult> ChangePasswordAsync(HttpContext context, IAntiforgery antiforgery, UserService users, TimeProvider time)
    {
        IFormCollection? form = await ReadFormAsync(context, antiforgery);
        if (form is null || !Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out Guid id))
        {
            return Results.LocalRedirect("/account?error=expired");
        }

        string password = form["newPassword"].ToString();
        if (password != form["repeatPassword"].ToString())
        {
            return Results.LocalRedirect("/account?error=mismatch");
        }

        try
        {
            PasswordChange change = await users.ChangeOwnPasswordAsync(id, form["currentPassword"].ToString(), password, context.RequestAborted);
            if (change != PasswordChange.Changed)
            {
                return Results.LocalRedirect(change == PasswordChange.Throttled ? "/account?error=throttled" : "/account?error=current");
            }
        }
        catch (CentralException)
        {
            return Results.LocalRedirect("/account?error=length");
        }

        // The new password ends every session of the account; this one is given a fresh cookie.
        UserInfo user = (await users.GetAsync(id, context.RequestAborted))!;
        AuthenticationProperties? properties = (await context.AuthenticateAsync(Cookies)).Properties;
        bool viaProvider = context.User.HasClaim(CentralClaims.ViaProvider, "true");
        await context.SignInAsync(Cookies, CentralClaims.PrincipalFor(user, time.GetUtcNow(), viaProvider, context.User), properties);
        return Results.LocalRedirect("/account?changed=1");
    }

    private static async Task<IResult> SetPhotoAsync(HttpContext context, IAntiforgery antiforgery, UserService users)
    {
        IFormCollection? form = await ReadFormAsync(context, antiforgery);
        if (form is null || !Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out Guid id))
        {
            return Results.LocalRedirect("/account?error=expired");
        }

        if (form.Files.GetFile("photo") is not { Length: > 0 and <= UserService.MaxPhotoBytes } file)
        {
            return Results.LocalRedirect("/account?error=photo");
        }

        byte[] content = new byte[file.Length];
        await using (Stream stream = file.OpenReadStream())
        {
            await stream.ReadExactlyAsync(content, context.RequestAborted);
        }

        try
        {
            await users.SetOwnPhotoAsync(id, content, context.RequestAborted);
            return Results.LocalRedirect("/account?changed=photo");
        }
        catch (CentralException)
        {
            return Results.LocalRedirect("/account?error=photo");
        }
    }

    private static async Task<IResult> RemovePhotoAsync(HttpContext context, IAntiforgery antiforgery, UserService users)
    {
        if (await ReadFormAsync(context, antiforgery) is null || !Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out Guid id))
        {
            return Results.LocalRedirect("/account?error=expired");
        }

        await users.RemoveOwnPhotoAsync(id, context.RequestAborted);
        return Results.LocalRedirect("/account?changed=photo-removed");
    }

    // The own photo, and every photo for those who manage the accounts. The same "not found" for the rest.
    private static async Task<IResult> GetPhotoAsync(Guid id, HttpContext context, UserService users, IAuthorizationService authorization)
    {
        bool own = context.User.FindFirstValue(ClaimTypes.NameIdentifier) == id.ToString();
        if ((!own && !(await authorization.AuthorizeAsync(context.User, Policies.ManageUsers)).Succeeded)
            || await users.GetPhotoAsync(id, context.RequestAborted) is not { } photo)
        {
            return Results.NotFound();
        }

        context.Response.Headers.CacheControl = "private, no-cache"; // asked again every time, so a sign-out counts; the ETag gives 304
        return Results.File(photo.Content, "image/jpeg", entityTag: new EntityTagHeaderValue($"\"{photo.Version}\""));
    }

    private static async Task<IResult> LogoutAsync(
        HttpContext context, IAntiforgery antiforgery, IOptions<CentralOptions> options, ILogger<ExternalSignIn> logger,
        SessionRegistry sessions, UiText text)
    {
        if (await ReadFormAsync(context, antiforgery) is null)
        {
            return Results.LocalRedirect("/");
        }

        bool viaProvider = context.User.HasClaim(CentralClaims.ViaProvider, "true");
        bool toProvider = false;
        if (viaProvider && options.Value.Oidc.Enabled)
        {
            try
            {
                OpenIdConnectOptions handler = context.RequestServices.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OidcSetup.Scheme);
                var configuration = await handler.ConfigurationManager!.GetConfigurationAsync(context.RequestAborted);
                if (!string.IsNullOrEmpty(configuration.EndSessionEndpoint))
                {
                    // Before the cookie goes: the handler takes the id_token_hint from it.
                    await context.SignOutAsync(OidcSetup.Scheme, new AuthenticationProperties { RedirectUri = "/login" });
                    toProvider = true;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogProviderUnavailable(logger, ex);
            }
        }

        // Also ends the circuits of other open tabs, at their next check.
        sessions.Revoke(context.User);
        await context.SignOutAsync(Cookies);
        return toProvider ? ContinueByNavigation(context, text) : Results.LocalRedirect("/login");
    }

    // The content security policy (form-action 'self') also covers redirects that follow a form post, so a browser would not go
    // from /logout to the provider by a 302. A page that navigates there is not a form submission.
    private static IResult ContinueByNavigation(HttpContext context, UiText text)
    {
        string location = context.Response.Headers.Location.ToString();
        if (context.Response.StatusCode != StatusCodes.Status302Found || location.Length == 0)
        {
            return Results.LocalRedirect("/login");
        }

        context.Response.Headers.Remove("Location");
        context.Response.Headers.CacheControl = "no-store";
        context.Response.StatusCode = StatusCodes.Status200OK;
        string url = HtmlEncoder.Default.Encode(location);
        return Results.Content(
            $"<!DOCTYPE html><html lang=\"{text.Language}\"><head><meta charset=\"utf-8\"><meta http-equiv=\"refresh\" content=\"0;url={url}\">"
            + $"<title>{HtmlEncoder.Default.Encode(text["Account.SigningOut"])}</title></head><body><p><a href=\"{url}\">{HtmlEncoder.Default.Encode(text["Account.ContinueSignOut"])}</a></p></body></html>",
            "text/html; charset=utf-8");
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "The identity provider could not be used.")]
    private static partial void LogProviderUnavailable(ILogger logger, Exception exception);
}
