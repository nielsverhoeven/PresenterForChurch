// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Pfc.Central.Auth;

/// <summary>
/// The OpenID Connect handler. Its own identity is not kept: a validated sign-in becomes the same cookie principal as a password
/// sign-in (<see cref="CentralClaims.PrincipalFor"/>).
/// </summary>
internal static partial class OidcSetup
{
    public const string Scheme = OpenIdConnectDefaults.AuthenticationScheme;

    private const string IssuerItem = "pfc.iss";
    private const string IdTokenItem = "pfc.id";

    public static void AddOidcSignIn(this IServiceCollection services, AuthenticationBuilder authentication, IConfiguration configuration)
    {
        services.AddOptions<CentralOptions>()
            .Validate(o => !o.Oidc.Enabled || (Uri.TryCreate(o.Oidc.Authority, UriKind.Absolute, out Uri? authority)
                    && (authority.Scheme == Uri.UriSchemeHttps || (o.AllowInsecureHttp && authority.Scheme == Uri.UriSchemeHttp))),
                "Central:Oidc:Authority must be an https:// address (http only with Central:AllowInsecureHttp).")
            .Validate(o => !o.Oidc.Enabled || !string.IsNullOrWhiteSpace(o.Oidc.ClientId), "Central:Oidc:ClientId is required.")
            .Validate(o => o.Oidc.RoleMap.Values.Concat(o.Oidc.DefaultRoles).All(v => RolePermissions.TryParse(v, out _)),
                "Central:Oidc:RoleMap and DefaultRoles take the role names Viewer, LibraryEditor, ServicePlanner and Admin.")
            .ValidateOnStart();

        // Without the section switched on there is no handler at all: it would check its settings on every request.
        if (!configuration.GetValue<bool>(OidcOptions.Section + ":Enabled"))
        {
            return;
        }

        authentication.AddOpenIdConnect(Scheme, _ => { });
        services.AddOptions<OpenIdConnectOptions>(Scheme)
            .Configure<IOptions<CentralOptions>>((handler, central) => Configure(handler, central.Value));
    }

    private static void Configure(OpenIdConnectOptions handler, CentralOptions central)
    {
        OidcOptions oidc = central.Oidc;
        handler.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        handler.SignOutScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        handler.Authority = oidc.Authority;
        handler.ClientId = oidc.ClientId;
        handler.ClientSecret = string.IsNullOrEmpty(oidc.ClientSecret) ? null : oidc.ClientSecret;
        handler.CallbackPath = oidc.CallbackPath;
        handler.SignedOutCallbackPath = oidc.SignedOutCallbackPath;
        handler.SignedOutRedirectUri = "/login";

        // No front-channel sign-out: a request from elsewhere must not end a session here.
        handler.RemoteSignOutPath = PathString.Empty;
        handler.ResponseType = OpenIdConnectResponseType.Code;
        handler.UsePkce = true;
        handler.SaveTokens = false;
        handler.GetClaimsFromUserInfoEndpoint = true;
        handler.MapInboundClaims = false;
        handler.RequireHttpsMetadata = !central.AllowInsecureHttp;

        // A redirect, not a form post: the content security policy limits where forms may go.
        handler.AuthenticationMethod = OpenIdConnectRedirectBehavior.RedirectGet;
        handler.Scope.Clear();
        foreach (string scope in oidc.Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            handler.Scope.Add(scope);
        }

        // Only listed claims of the user information reach the principal.
        foreach (string claim in new[] { "email_verified", "preferred_username", oidc.RoleClaim })
        {
            handler.ClaimActions.MapJsonKey(claim, claim);
        }

        // Over plain HTTP (a test on this machine) SameSite=None cookies are not kept: use a GET back and Lax cookies.
        if (central.AllowInsecureHttp)
        {
            handler.ResponseMode = OpenIdConnectResponseMode.Query;
            foreach (CookieBuilder cookie in new[] { handler.CorrelationCookie, handler.NonceCookie })
            {
                cookie.SameSite = SameSiteMode.Lax;
                cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            }
        }

        handler.Events.OnTokenValidated = context =>
        {
            context.Properties!.Items[IssuerItem] = context.SecurityToken.Issuer;
            context.Properties.Items[IdTokenItem] = context.TokenEndpointResponse?.IdToken;
            return Task.CompletedTask;
        };
        handler.Events.OnTicketReceived = OnTicketReceivedAsync;
        handler.Events.OnRedirectToIdentityProviderForSignOut = context =>
        {
            // Next to the id_token_hint; a provider that has the hint no longer (another browser session) still knows who asks.
            context.ProtocolMessage.ClientId = context.Options.ClientId;
            return Task.CompletedTask;
        };
        handler.Events.OnRemoteFailure = context =>
        {
            ILogger logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<ExternalSignIn>>();
            LogRemoteFailure(logger, context.Failure?.GetType().Name, Printable(context.Failure?.Message));
            context.Response.Redirect("/login?error=sso");
            context.HandleResponse();
            return Task.CompletedTask;
        };
    }

    private static async Task OnTicketReceivedAsync(TicketReceivedContext context)
    {
        IServiceProvider services = context.HttpContext.RequestServices;
        CentralOptions central = services.GetRequiredService<IOptions<CentralOptions>>().Value;
        AuthenticationProperties properties = context.Properties!;
        properties.Items.Remove(IssuerItem, out string? issuer);
        properties.Items.Remove(IdTokenItem, out string? idToken);
        ExternalSignInResult result = await services.GetRequiredService<ExternalSignIn>().ResolveAsync(
            context.Principal?.Claims ?? Enumerable.Empty<Claim>(), issuer ?? string.Empty, central.Oidc, context.HttpContext.RequestAborted);
        if (result.User is null)
        {
            LogRefused(services.GetRequiredService<ILogger<ExternalSignIn>>(), result.Status);
            context.Response.Redirect("/login?error=" + result.Status switch
            {
                ExternalSignInStatus.NoEmail => "noemail",
                ExternalSignInStatus.EmailNotVerified => "unverified",
                ExternalSignInStatus.Disabled => "disabled",
                ExternalSignInStatus.Conflict => "conflict",
                _ => "sso",
            });
            context.HandleResponse();
            return;
        }

        context.Principal = CentralClaims.PrincipalFor(result.User, services.GetRequiredService<TimeProvider>().GetUtcNow(), viaProvider: true);

        // Not sliding: the person goes past the provider again after the cookie lifetime, so that changes there arrive.
        properties.AllowRefresh = false;

        // The one token that is kept, inside the encrypted cookie: providers ask for it as id_token_hint at sign-out.
        if (idToken is not null)
        {
            properties.StoreTokens([new AuthenticationToken { Name = OpenIdConnectParameterNames.IdToken, Value = idToken }]);
        }
    }

    private static string Printable(string? text)
    {
        string clean = new([.. (text ?? string.Empty).Take(500).Select(c => char.IsControl(c) ? ' ' : c)]);
        return clean;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sign-in at the identity provider failed: {Type}: {Reason}")]
    private static partial void LogRemoteFailure(ILogger logger, string? type, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sign-in through the identity provider was refused: {Status}.")]
    private static partial void LogRefused(ILogger logger, ExternalSignInStatus status);
}
