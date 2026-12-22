// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Pfc.Central.Tests;

/// <summary>
/// A small OpenID Connect provider on 127.0.0.1 for the tests: discovery, keys, authorize (no sign-in page: <see cref="Person"/>
/// is who signs in), token with PKCE and client secret, user information and end of session.
/// </summary>
internal sealed class TestIdentityProvider : IAsyncDisposable
{
    public const string ClientId = "pfc-central";
    public const string ClientSecret = "invented-client-secret";

    private static readonly string[] CodeOnly = ["code"];
    private static readonly string[] PublicSubjects = ["public"];
    private static readonly string[] Rs256 = ["RS256"];

    private readonly WebApplication _app;
    private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = "test" };
    private readonly ConcurrentDictionary<string, Grant> _codes = new();
    private readonly ConcurrentDictionary<string, bool> _idTokens = new();
    private readonly ConcurrentDictionary<string, Dictionary<string, object>> _tokens = new();

    private TestIdentityProvider()
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.MapGet("/.well-known/openid-configuration", () => Results.Json(new Dictionary<string, object>
        {
            ["issuer"] = Issuer,
            ["authorization_endpoint"] = Issuer + "/authorize",
            ["token_endpoint"] = Issuer + "/token",
            ["userinfo_endpoint"] = Issuer + "/userinfo",
            ["jwks_uri"] = Issuer + "/keys",
            ["end_session_endpoint"] = AdvertisesEndSession ? Issuer + "/end" : string.Empty,
            ["response_types_supported"] = CodeOnly,
            ["subject_types_supported"] = PublicSubjects,
            ["id_token_signing_alg_values_supported"] = Rs256,
        }));
        _app.MapGet("/keys", () =>
        {
            RSAParameters p = _key.Rsa.ExportParameters(false);
            return Results.Json(new
            {
                keys = new[] { new { kty = "RSA", use = "sig", alg = "RS256", kid = _key.KeyId, n = Base64UrlEncoder.Encode(p.Modulus), e = Base64UrlEncoder.Encode(p.Exponent) } },
            });
        });
        _app.MapGet("/authorize", Authorize);
        _app.MapPost("/token", TokenAsync);
        _app.MapGet("/userinfo", (HttpRequest request) =>
            _tokens.TryGetValue(request.Headers.Authorization.ToString().Replace("Bearer ", string.Empty, StringComparison.Ordinal), out var claims)
                ? Results.Json(claims)
                : Results.Unauthorized());
        _app.MapGet("/end", (HttpRequest request) =>
        {
            SignOuts.Enqueue(request.Query.ToDictionary(q => q.Key, q => q.Value.ToString()));

            // As strict providers do: no way back without the ID token they gave.
            if (!_idTokens.ContainsKey(request.Query["id_token_hint"].ToString()))
            {
                return Results.BadRequest("id_token_hint missing");
            }

            return Results.Redirect($"{request.Query["post_logout_redirect_uri"]}?state={Uri.EscapeDataString(request.Query["state"].ToString())}");
        });
    }

    public string Issuer { get; private set; } = string.Empty;

    /// <summary>The claims of whoever signs in next (ID token and user information).</summary>
    public Dictionary<string, object> Person { get; set; } = [];

    /// <summary>Claims that only the user information gives.</summary>
    public Dictionary<string, object> UserInfoOnly { get; set; } = [];

    /// <summary>Answer the next authorization request with this error.</summary>
    public string? Error { get; set; }

    public bool AdvertisesEndSession { get; set; } = true;

    public ConcurrentQueue<Dictionary<string, string>> SignOuts { get; } = new();

    public static async Task<TestIdentityProvider> StartAsync()
    {
        var provider = new TestIdentityProvider();
        await provider._app.StartAsync();
        provider.Issuer = provider._app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return provider;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _key.Rsa.Dispose();
    }

    private IResult Authorize(HttpRequest request)
    {
        IQueryCollection q = request.Query;
        string back = q["redirect_uri"].ToString();
        string state = Uri.EscapeDataString(q["state"].ToString());
        if (Error is not null)
        {
            return Results.Redirect($"{back}?error={Error}&error_description=invented&state={state}");
        }

        if (q["client_id"] != ClientId || q["response_type"] != "code" || q["code_challenge_method"] != "S256" || string.IsNullOrEmpty(q["code_challenge"]))
        {
            return Results.BadRequest("Authorization code flow with PKCE expected.");
        }

        string code = Guid.NewGuid().ToString("N");
        _codes[code] = new Grant(q["nonce"].ToString(), q["code_challenge"].ToString(), back, new(Person), new(UserInfoOnly));
        return Results.Redirect($"{back}?code={code}&state={state}");
    }

    private async Task<IResult> TokenAsync(HttpRequest request)
    {
        IFormCollection form = await request.ReadFormAsync();
        if (form["client_id"] != ClientId || form["client_secret"] != ClientSecret
            || !_codes.TryRemove(form["code"].ToString(), out Grant? grant) || form["redirect_uri"] != grant.RedirectUri
            || Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString()))) != grant.Challenge)
        {
            return Results.Json(new { error = "invalid_grant" }, statusCode: StatusCodes.Status400BadRequest);
        }

        var claims = new Dictionary<string, object>(grant.Person) { ["nonce"] = grant.Nonce };
        string idToken = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = ClientId,
            Claims = claims,
            IssuedAt = DateTime.UtcNow,
            NotBefore = DateTime.UtcNow.AddMinutes(-1),
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.RsaSha256),
        });
        _idTokens[idToken] = true;
        string accessToken = Guid.NewGuid().ToString("N");
        var info = new Dictionary<string, object>(grant.Person);
        foreach ((string key, object value) in grant.UserInfoOnly)
        {
            info[key] = value;
        }

        _tokens[accessToken] = info;
        return Results.Json(new { id_token = idToken, access_token = accessToken, token_type = "Bearer", expires_in = 300 });
    }

    private sealed record Grant(
        string Nonce, string Challenge, string RedirectUri, Dictionary<string, object> Person, Dictionary<string, object> UserInfoOnly);
}
