// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using Pfc.Central.Api;
using Pfc.Central.Contracts;

namespace Pfc.Central.Web;

internal static class SecurityMiddleware
{
    public const string ContentSecurityPolicy =
        "default-src 'self'; img-src 'self' data: blob:; style-src 'self' 'unsafe-inline'; connect-src 'self' ws: wss:; "
        + "frame-ancestors 'none'; base-uri 'self'; form-action 'self'";

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        IHeaderDictionary headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers.ContentSecurityPolicy = ContentSecurityPolicy;
        return next(context);
    });

    /// <summary>Refuses plain-HTTP API calls (after forwarded headers); calls from the machine itself are exempt.</summary>
    public static IApplicationBuilder UseHttpsOnlyApi(this IApplicationBuilder app) => app.Use((context, next) =>
        !context.Request.IsHttps && context.Request.Path.StartsWithSegments(SyncProtocol.BasePath) && !IsLoopback(context)
            ? ApiResults.Error(ErrorCodes.HttpsRequired, "Use HTTPS.").ExecuteAsync(context)
            : next(context));

    public static bool IsLoopback(HttpContext context) =>
        context.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address);
}
