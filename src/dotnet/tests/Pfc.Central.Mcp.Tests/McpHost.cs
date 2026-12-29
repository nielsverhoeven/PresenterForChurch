// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Pfc.Central.Contracts;
using Pfc.Central.Persistence;
using Pfc.Central.Services;
using Pfc.Central.Tests;

namespace Pfc.Central.Mcp.Tests;

/// <summary>A real PfC Central on a port of this machine, and ways to reach it through the MCP server.</summary>
internal sealed class McpHost : IAsyncDisposable
{
    private readonly CentralFactory _central = new();
    private readonly List<IAsyncDisposable> _open = [];

    public McpHost()
    {
        _central.UseKestrel(0);
        _central.StartServer();
        CentralUrl = _central.ClientOptions.BaseAddress.ToString();
    }

    public CentralFactory Central => _central;

    public string CentralUrl { get; }

    public async Task<string> KeyAsync(UserRoles roles = UserRoles.Admin, bool canWrite = true)
    {
        UserInfo user = await _central.Get<UserService>().CreateAsync($"{Guid.NewGuid():N}@example.org", "Someone", CentralFactory.AdminPassword, roles, "test");
        return (await _central.Get<ApiKeyService>().CreateAsync(user.Id, "Assistant", canWrite, 30)).Key;
    }

    /// <summary>A client of the MCP server as a process of its own, the way an AI application starts it.</summary>
    public async Task<McpClient> StdioAsync(string key, params (string Name, string Value)[] settings)
    {
        var environment = new Dictionary<string, string?> { [McpSettings.UrlVariable] = CentralUrl, [McpSettings.KeyVariable] = key };
        foreach ((string name, string value) in settings)
        {
            environment[name] = value;
        }

        McpClient client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Command = "dotnet",
            Arguments = [typeof(McpProgram).Assembly.Location],
            EnvironmentVariables = environment,
        }));
        _open.Add(client);
        return client;
    }

    /// <summary>The MCP server over HTTP; returns the address of its endpoint.</summary>
    public async Task<Uri> HttpAsync(params (string Name, string? Value)[] settings)
    {
        WebApplication app = McpProgram.BuildHttp(builder =>
        {
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration.AddInMemoryCollection([
                new KeyValuePair<string, string?>(McpSettings.UrlVariable, CentralUrl), .. settings.Select(s => KeyValuePair.Create(s.Name, s.Value)),
            ]);
        });
        await app.StartAsync();
        _open.Add(app);
        return new Uri(app.Urls.Single() + McpProgram.Endpoint);
    }

    public async Task<McpClient> ConnectAsync(Uri endpoint, string? bearer)
    {
        McpClient client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = endpoint,
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = bearer is null ? null : new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer },
        }));
        _open.Add(client);
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (IAsyncDisposable item in Enumerable.Reverse(_open))
        {
            await item.DisposeAsync();
        }

        await _central.DisposeAsync();
    }
}

internal static class ToolCalls
{
    /// <summary>Calls a tool with the properties of <paramref name="arguments"/> and gives its structured answer.</summary>
    public static async Task<JsonElement> UseAsync(this McpClient client, string tool, object? arguments = null)
    {
        CallToolResult result = await CallAsync(client, tool, arguments);
        Assert.False(result.IsError is true, $"{tool}: {Text(result)}");
        Assert.NotNull(result.StructuredContent);
        return JsonSerializer.SerializeToElement(result.StructuredContent);
    }

    /// <summary>Calls a tool that should refuse and gives its message.</summary>
    public static async Task<string> RefusedAsync(this McpClient client, string tool, object? arguments = null)
    {
        CallToolResult result = await CallAsync(client, tool, arguments);
        Assert.True(result.IsError is true, $"{tool} did not refuse: {Text(result)}");
        return Text(result);
    }

    private static async Task<CallToolResult> CallAsync(McpClient client, string tool, object? arguments) =>
        await client.CallToolAsync(tool, JsonSerializer.SerializeToElement(arguments ?? new { }, CentralJson.Options)
            .EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value));

    private static string Text(CallToolResult result) => string.Join('\n', result.Content.OfType<TextContentBlock>().Select(t => t.Text));
}
