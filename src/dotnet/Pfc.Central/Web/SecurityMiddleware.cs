// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using Microsoft.AspNetCore.Http.Features;
using Pfc.Central.Api;
using Pfc.Central.Contracts;

namespace Pfc.Central.Web;

internal static class SecurityMiddleware
{
    public const string ContentSecurityPolicy =
        "default-src 'self'; img-src 'self' data: blob:; style-src 'self' 'unsafe-inline'; connect-src 'self' ws: wss:; "
        + "frame-ancestors 'none'; base-uri 'self'; form-action 'self'";

    public const long MaxFormBytes = 64 * 1024;

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        IHeaderDictionary headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers.ContentSecurityPolicy = ContentSecurityPolicy;
        return next(context);
    });

    /// <summary>The sign-in forms are small, and anyone may post them: refuses a body over <see cref="MaxFormBytes"/>.</summary>
    public static IApplicationBuilder UseSmallAccountForms(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        PathString path = context.Request.Path;
        if (!HttpMethods.IsPost(context.Request.Method)
            || !(path.StartsWithSegments("/account") || path.StartsWithSegments("/logout")
                || path.StartsWithSegments("/login") || path.StartsWithSegments("/setup")
                || path.StartsWithSegments("/settings")))
        {
            return next(context);
        }

        if (context.Request.ContentLength > MaxFormBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return Task.CompletedTask;
        }

        // A body without a length is cut off while it is read.
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = MaxFormBytes;
        }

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
