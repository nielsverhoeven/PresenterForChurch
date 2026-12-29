// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Pfc.Central.Mcp;

/// <summary>
/// Says which argument of a tool is missing or has the wrong form. Without this the assistant only hears that "an error occurred",
/// and cannot correct itself.
/// </summary>
internal static class ArgumentCheck
{
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Filter(McpRequestHandler<CallToolRequestParams, CallToolResult> next) => async (context, cancellationToken) =>
    {
        if (context.MatchedPrimitive is McpServerTool tool)
        {
            Check(tool.ProtocolTool.InputSchema, context.Params?.Arguments ?? new Dictionary<string, JsonElement>());
        }

        try
        {
            return await next(context, cancellationToken);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        {
            throw new McpException($"The arguments do not have the form that the input schema of {context.Params?.Name} describes.", ex);
        }
    };

    private static void Check(JsonElement schema, IDictionary<string, JsonElement> arguments)
    {
        JsonElement properties = schema.TryGetProperty("properties", out JsonElement p) ? p : default;
        string[] known = properties.ValueKind == JsonValueKind.Object ? [.. properties.EnumerateObject().Select(x => x.Name)] : [];
        if (arguments.Keys.Except(known).ToArray() is { Length: > 0 } unknown)
        {
            throw new McpException($"There is no argument {string.Join(", ", unknown)}. The arguments are: {string.Join(", ", known)}.");
        }

        if (schema.TryGetProperty("required", out JsonElement required)
            && required.EnumerateArray().Select(r => r.GetString()!).Where(r => !arguments.ContainsKey(r)).ToArray() is { Length: > 0 } missing)
        {
            throw new McpException($"Missing: {string.Join(", ", missing)}.");
        }

        foreach ((string name, JsonElement value) in arguments)
        {
            if (Problem(properties.GetProperty(name), value) is { } problem)
            {
                throw new McpException($"{name} {problem}");
            }
        }
    }

    private static string? Problem(JsonElement schema, JsonElement value)
    {
        string[] types = !schema.TryGetProperty("type", out JsonElement type) ? []
            : type.ValueKind == JsonValueKind.Array ? [.. type.EnumerateArray().Select(t => t.GetString()!)]
            : [type.GetString()!];
        string given = value.ValueKind switch
        {
            JsonValueKind.String => "string",
            JsonValueKind.Number => value.TryGetInt64(out _) ? "integer" : "number",
            JsonValueKind.True or JsonValueKind.False => "boolean",
            JsonValueKind.Array => "array",
            JsonValueKind.Null => "null",
            _ => "object",
        };
        if (types.Length > 0 && !types.Contains(given))
        {
            return $"has to be of type {string.Join(" or ", types.Where(t => t != "null"))}.";
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        string text = value.GetString()!;
        if (schema.TryGetProperty("enum", out JsonElement names))
        {
            string[] allowed = [.. names.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.String).Select(n => n.GetString()!)];
            return allowed.Contains(text, StringComparer.OrdinalIgnoreCase) ? null : $"is one of: {string.Join(", ", allowed)}.";
        }

        return (schema.TryGetProperty("format", out JsonElement format) ? format.GetString() : null) switch
        {
            "uuid" when !Guid.TryParseExact(text, "D", out _) => "is not an id. Take the id from the answer of a list or search tool.",
            "date" when !DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) => "is written as yyyy-MM-dd, for example 2027-01-31.",
            _ => null,
        };
    }
}
