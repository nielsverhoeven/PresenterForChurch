// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pfc.Central;
using Pfc.Central.Api;
using Pfc.Central.Auth;
using Pfc.Central.Components;
using Pfc.Central.Contracts;
using Pfc.Central.Persistence;
using Pfc.Central.Resources;
using Pfc.Central.Services;
using Pfc.Central.Web;
using Pfc.Domain;

// "--healthcheck": ask the running server on this machine for /healthz and exit with 0 or 1 (the container health check;
// the runtime image has no curl).
if (args.Contains("--healthcheck"))
{
    string port = Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")?.Split(';')[0] is { Length: > 0 } p ? p : "8080";
    try
    {
        using var probe = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        using HttpResponseMessage answer = await probe.GetAsync(new Uri($"http://127.0.0.1:{port}/healthz"));
        return answer.IsSuccessStatusCode ? 0 : 1;
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    {
        return 1;
    }
}

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(k => k.AddServerHeader = false);
builder.Services.AddCentralServices(builder.Configuration);
builder.Services.AddCentralAuth(builder.Configuration);
builder.Services.AddAntiforgery();

// Secure over HTTPS. "Always" would make every page fail on the plain-HTTP requests that are allowed (from the machine itself).
builder.Services.Configure<AntiforgeryOptions>(antiforgery => antiforgery.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddLibraryApiDocument();
builder.Services.AddRateLimiter(limiter =>
{
    limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    limiter.OnRejected = async (rejected, cancellationToken) =>
    {
        HttpContext context = rejected.HttpContext;
        const string TextKey = "Account.TooMany";
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            await ApiResults.Error(ErrorCodes.RateLimited, UiStrings.Get(TextKey, UiLanguages.Default)).ExecuteAsync(context);
        }
        else
        {
            // Before the person is known, so in the preferred language of the church.
            string language = await context.RequestServices.GetRequiredService<LanguageService>().GetPreferredAsync(cancellationToken);
            context.Response.ContentType = "text/plain; charset=utf-8";
            await context.Response.WriteAsync(UiStrings.Get(TextKey, language), cancellationToken);
        }
    };
    PerAddress(limiter, SyncApi.EnrolRateLimit);
    PerAddress(limiter, LibraryEndpoints.RateLimit, 600);
    PerAddress(limiter, AccountEndpoints.SignInRateLimit);
    PerAddress(limiter, AccountEndpoints.PhotoRateLimit);
});

WebApplication app = builder.Build();
CentralOptions options = app.Services.GetRequiredService<IOptions<CentralOptions>>().Value;

if (options.TrustForwardedHeaders)
{
    var forwarded = new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost,
    };

    // The proxy in front of a container or of Azure has no fixed address.
    forwarded.KnownIPNetworks.Clear();
    forwarded.KnownProxies.Clear();
    app.UseForwardedHeaders(forwarded);
}

app.UseSecurityHeaders();
if (!app.Environment.IsDevelopment() && !options.AllowInsecureHttp)
{
    app.UseHttpsOnlyApi();
    app.UseHsts();

    // Health checks come over plain HTTP from the machine or the platform.
    app.UseWhen(
        context => !context.Request.Path.StartsWithSegments("/healthz") && !SecurityMiddleware.IsLoopback(context),
        branch => branch.UseHttpsRedirection());
}

app.UseRouting();
app.UseRateLimiter();
app.UseSmallAccountForms();
app.UseAuthentication();
app.UseAuthorization();
app.UsePageLanguage();
app.UseAntiforgery();

app.MapGet("/healthz", async (IDbContextFactory<CentralDbContext> contexts, CancellationToken cancellationToken) =>
{
    try
    {
        await using CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        await db.State.AsNoTracking().AnyAsync(cancellationToken);
        return Results.Json(new { status = "ok" });
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        return Results.Json(new { status = "database unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}).AllowAnonymous();
app.MapSyncApi();
app.MapLibraryApi();
app.MapAccountEndpoints();
app.MapBlobEndpoints();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

await app.RunAsync();
return 0;

static void PerAddress(RateLimiterOptions limiter, string policy, int perMinute = 10) => limiter.AddPolicy(policy, context =>
    RateLimitPartition.GetFixedWindowLimiter(
        string.Create(CultureInfo.InvariantCulture, $"{policy}:{Client(context.Connection.RemoteIpAddress)}"),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

// One IPv6 client has a whole /64 of addresses to choose from: count them as one.
static IPAddress? Client(IPAddress? address)
{
    if (address is null || address.AddressFamily != AddressFamily.InterNetworkV6)
    {
        return address;
    }

    if (address.IsIPv4MappedToIPv6)
    {
        return address.MapToIPv4();
    }

    byte[] bytes = address.GetAddressBytes();
    bytes.AsSpan(8).Clear();
    return new IPAddress(bytes);
}

/// <summary>The entry point, public for the tests.</summary>
public partial class Program;
