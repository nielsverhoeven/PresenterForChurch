// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Pfc.Desktop.Ai;

/// <summary>
/// The tools as an AI tool sees them. The application runs them; <see cref="AiBridge"/> only needs their descriptions, so that it can
/// answer "which tools are there" while the application is closed.
/// </summary>
public static class AiToolCatalog
{
    /// <summary>The name under which the server is registered in AI tools.</summary>
    public const string ServerName = "presenter-for-church";

    /// <summary>What an AI tool is told about the server as a whole.</summary>
    public const string Instructions = """
        Presenter for Church shows songs, Bible passages, texts and pictures on the screens of a church. These tools work on the
        copy of the application that runs on this computer.
        - A service is an ordered list of items; an item has slides. One service is open in the application.
        - Prepare a service: find songs with desktop_search_songs, then desktop_create_service and desktop_add_service_item. Look
          things up instead of guessing ids. Do not write lyrics or Bible text from memory: use what is in the library, or text
          that the user gives you.
        - desktop_show_* tools change what the congregation sees at that moment. Use them only when the user asks for it. They
          work only when the operator has allowed live control in the settings. Check with desktop_get_status when in doubt.
        - Slide numbers and positions count from 1. Item ids come from desktop_get_service.
        """;

    /// <summary>JSON of arguments and results: camelCase, no nulls, enum names, letters with accents as they are.</summary>
    public static JsonSerializerOptions Json { get; } = CreateJson();

    /// <summary>The version of the application.</summary>
    public static string Version =>
        (typeof(AiToolCatalog).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    /// <summary>Who we are, for the protocol.</summary>
    public static Implementation ServerInfo => new() { Name = ServerName, Title = "Presenter for Church", Version = Version };

    /// <summary>Makes the tools. Without <paramref name="target"/> they can be described but not run.</summary>
    public static IReadOnlyDictionary<string, McpServerTool> Create(DesktopTools? target) =>
        typeof(DesktopTools).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() is not null)
            .Select(m => McpServerTool.Create(
                m,
                _ => target ?? throw new InvalidOperationException("These tools are descriptions only."),
                new McpServerToolCreateOptions { SerializerOptions = Json }))
            .ToDictionary(t => t.ProtocolTool.Name, StringComparer.Ordinal);

    /// <summary>A result that tells the AI tool what went wrong and what to do about it.</summary>
    public static CallToolResult Problem(string message) => new() { IsError = true, Content = [new TextContentBlock { Text = message }] };

    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            // The result is read by a program, never put in a web page.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        options.MakeReadOnly();
        return options;
    }
}
