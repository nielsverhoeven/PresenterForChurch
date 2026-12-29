// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Pfc.Desktop.Ai;

/// <summary>
/// How AI tools are told where the application is: an extension file for the Claude desktop app (an MCP bundle, <c>.mcpb</c>: a zip
/// with a <c>manifest.json</c>), and the texts for other tools. The file is made on this computer and points to the installed
/// application, so it only works here. The configuration files of AI tools are never touched.
/// </summary>
public static class ClaudeExtension
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The program and arguments that start the bridge.</summary>
    public static (string Command, IReadOnlyList<string> Args) Launch()
    {
        string exe = Environment.ProcessPath ?? "pfc-desktop";
        // During development the application runs inside "dotnet".
        return string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase)
            ? (exe, [Path.Join(AppContext.BaseDirectory, "pfc-desktop.dll"), AiBridge.Argument])
            : (exe, [AiBridge.Argument]);
    }

    /// <summary>The command that adds the application to Claude Code, for every folder of this user.</summary>
    public static string ClaudeCodeCommand()
    {
        (string command, IReadOnlyList<string> args) = Launch();
        return $"claude mcp add --transport stdio --scope user {AiToolCatalog.ServerName} -- {string.Join(' ', args.Prepend(command).Select(Quote))}";
    }

    /// <summary>The configuration that most other AI tools read (<c>mcpServers</c>).</summary>
    public static string ConfigurationJson()
    {
        (string command, IReadOnlyList<string> args) = Launch();
        return JsonSerializer.Serialize(
            new { mcpServers = new Dictionary<string, object> { [AiToolCatalog.ServerName] = new { command, args } } },
            Indented);
    }

    /// <summary>Writes the extension file and returns its path.</summary>
    public static string Write(string folder)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Join(folder, AiToolCatalog.ServerName + ".mcpb");
        using FileStream file = File.Create(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);
        using (var manifest = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
        {
            manifest.Write(Manifest());
        }

        using (var readme = new StreamWriter(zip.CreateEntry("README.md").Open()))
        {
            readme.Write("This extension starts Presenter for Church as installed on this computer. It contains no program of its own.\n");
        }

        return path;
    }

    /// <summary>The manifest (MCPB manifest 0.3).</summary>
    internal static string Manifest()
    {
        (string command, IReadOnlyList<string> args) = Launch();
        return JsonSerializer.Serialize(
            new
            {
                manifest_version = "0.3",
                name = AiToolCatalog.ServerName,
                display_name = "Presenter for Church",
                version = AiToolCatalog.Version,
                description = "Prepare services and operate Presenter for Church on this computer.",
                author = new { name = "Presenter for Church contributors", url = "https://github.com/nielsverhoeven/PresenterForChurch" },
                license = "GPL-3.0-only",
                server = new { type = "binary", entry_point = "README.md", mcp_config = new { command, args } },
                tools = AiToolCatalog.Create(null).Values.Select(t => new { name = t.ProtocolTool.Name, description = t.ProtocolTool.Title }),
            },
            Indented);
    }

    private static string Quote(string text) => text.Contains(' ', StringComparison.Ordinal) ? "\"" + text + "\"" : text;
}
