// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Pfc.Central.Contracts;

namespace Pfc.Central.Api;

/// <summary>The OpenAPI description of the library API.</summary>
internal static class ApiDocument
{
    /// <summary>
    /// Next to the documented content type of a body, so that a request without one (or with the default of a tool)
    /// reaches the call and gets its answer, not "there is no such call". Left out of the description.
    /// </summary>
    public const string AnyType = "*/*";

    private const string Scheme = "apiKey";

    public static IServiceCollection AddLibraryApiDocument(this IServiceCollection services)
    {
        // The schemas are made with these options: they have to match CentralJson, which writes the answers.
        services.ConfigureHttpJsonOptions(json =>
        {
            json.SerializerOptions.DefaultIgnoreCondition = CentralJson.Options.DefaultIgnoreCondition;
            json.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        });

        // In development too: the endpoints answer with their own error.
        services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = false);
        return services.AddOpenApi(LibraryEndpoints.DocumentName, options =>
        {
            options.ShouldInclude = endpoint => endpoint.GroupName == LibraryEndpoints.DocumentName;
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info = new OpenApiInfo
                {
                    Title = "PfC Central library API",
                    Version = "v" + LibraryApi.Version,
                    Description = "Songs, services, themes, Bibles and media of a church. Make an API key in the web pages under API keys and send it as "
                        + "\"Authorization: Bearer pfc_...\". To change or delete an item, send its revision as If-Match. "
                        + "Errors are {\"code\", \"message\"}. Guide: docs/api.md in the repository of Presenter for Church.",
                };
                document.Components ??= new OpenApiComponents();
                document.Components.SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>
                {
                    [Scheme] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", Description = "A personal API key" },
                };
                document.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(Scheme, document)] = [] }];
                foreach (OpenApiOperation operation in document.Paths.Values.SelectMany(p => p.Operations?.Values.ToArray() ?? []))
                {
                    operation.RequestBody?.Content?.Remove(AnyType);
                }

                return Task.CompletedTask;
            });
        });
    }
}
