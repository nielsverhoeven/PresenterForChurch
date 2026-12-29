// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.AspNetCore.Components.Endpoints;
using Pfc.Central.Contracts;
using Pfc.Central.Resources;
using Pfc.Central.Services;

namespace Pfc.Central.Web;

/// <summary>Sets the language of the texts for pages and forms, after the person is known.</summary>
internal static class LanguageMiddleware
{
    public static IApplicationBuilder UsePageLanguage(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (NeedsText(context))
        {
            context.RequestServices.GetRequiredService<UiText>().Use(
                await context.RequestServices.GetRequiredService<LanguageService>().ForAsync(context));
        }

        await next(context);
    });

    // Not for the sync API, files, scripts and the connection of a circuit: they show no texts.
    private static bool NeedsText(HttpContext context) =>
        context.GetEndpoint() is { } endpoint
        && (endpoint.Metadata.GetMetadata<ComponentTypeMetadata>() is not null
            || context.Request.Path.StartsWithSegments("/account")
            || context.Request.Path.StartsWithSegments("/settings")
            || context.Request.Path.StartsWithSegments("/logout"))
        && !context.Request.Path.StartsWithSegments(SyncProtocol.BasePath);
}
