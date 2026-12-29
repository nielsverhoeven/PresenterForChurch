// SPDX-License-Identifier: GPL-3.0-only
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Pfc.Desktop.Ai;

/// <summary>
/// <c>pfc-desktop mcp</c>: the program that an AI tool starts. It speaks MCP over standard input and output and hands every call to
/// the running application over <see cref="AiPipe"/>. AI tools start it when they start themselves, usually before the application
/// is open and long after it was closed; so it answers by itself which tools there are, connects at the first call, and connects
/// again when the application was restarted.
/// </summary>
public sealed class AiBridge : IAsyncDisposable
{
    /// <summary>The command-line word that starts the bridge instead of the application.</summary>
    public const string Argument = "mcp";

    /// <summary>What a call answers while the application is closed or does not allow AI tools.</summary>
    public const string NotReachable =
        "Presenter for Church does not answer. Ask the user to start it on this computer and to switch on \"Allow AI tools\" "
        + "in Settings, page \"AI tools\". Then try again; nothing has been changed.";

    private readonly string _pipeName;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Connection? _app;

    private sealed record Connection(McpClient Client, Stream Pipe) : IAsyncDisposable
    {
        // The client leaves the pipe open. As long as this end is open, Windows keeps the name taken for the application.
        public async ValueTask DisposeAsync()
        {
            await Pipe.DisposeAsync().ConfigureAwait(false);
            await Client.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Creates a bridge to the application behind a pipe.</summary>
    public AiBridge(string pipeName) => _pipeName = pipeName;

    /// <summary>Runs until the AI tool closes standard input.</summary>
    public static async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        await using var bridge = new AiBridge(AiPipe.Name);
        McpServerOptions options = bridge.ServerOptions();
        await using var transport = new StdioServerTransport(options);
        await using McpServer server = McpServer.Create(transport, options);
        await server.RunAsync(cancellationToken).ConfigureAwait(false);
        return 0;
    }

    /// <summary>The server side towards the AI tool.</summary>
    public McpServerOptions ServerOptions()
    {
        List<Tool> tools = [.. AiToolCatalog.Create(null).Values.Select(t => t.ProtocolTool)];
        return new McpServerOptions
        {
            ServerInfo = AiToolCatalog.ServerInfo,
            ServerInstructions = AiToolCatalog.Instructions,
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
            Handlers = new McpServerHandlers
            {
                ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult { Tools = tools }),
                CallToolHandler = async (request, ct) => await CallAsync(request.Params, request.Server.ClientInfo, ct).ConfigureAwait(false),
            },
        };
    }

    private async Task<CallToolResult> CallAsync(CallToolRequestParams call, Implementation? tool, CancellationToken ct)
    {
        Connection app;
        try
        {
            app = await ConnectAsync(tool, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsLostConnection(ex) && !ct.IsCancellationRequested)
        {
            return AiToolCatalog.Problem(NotReachable);
        }

        try
        {
            return await app.Client.CallToolAsync(new CallToolRequestParams { Name = call.Name, Arguments = call.Arguments }, ct).ConfigureAwait(false);
        }
        catch (McpProtocolException ex)
        {
            return AiToolCatalog.Problem(ex.Message);
        }
        catch (Exception ex) when (IsLostConnection(ex) && !ct.IsCancellationRequested)
        {
            // Not tried again: the call may have been carried out.
            await DropAsync(app).ConfigureAwait(false);
            return AiToolCatalog.Problem("The connection with Presenter for Church was lost during this call. Check with a desktop_get_ tool whether it was carried out before you try again.");
        }
    }

    private static bool IsLostConnection(Exception ex) =>
        ex is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException or ObjectDisposedException or McpException or InvalidOperationException;

    private async Task<Connection> ConnectAsync(Implementation? tool, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_app is { Client.Completion.IsCompleted: false } running)
            {
                return running;
            }

            if (_app is { } ended)
            {
                await DropAsync(ended).ConfigureAwait(false);
            }

            Stream pipe = await AiPipe.ConnectAsync(_pipeName, TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            try
            {
                McpClient client = await McpClient.CreateAsync(
                    new StreamClientTransport(pipe, pipe),
                    new McpClientOptions
                    {
                        ClientInfo = tool ?? new Implementation { Name = "unknown", Version = "0" },
                        InitializationTimeout = TimeSpan.FromSeconds(10),
                    },
                    cancellationToken: ct).ConfigureAwait(false);
                var made = new Connection(client, pipe);
                _app = made;
                // The application was closed: let go at once and not at the next call, so that it can listen again when it starts.
                _ = client.Completion.ContinueWith(_ => DropAsync(made), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                return made;
            }
            catch
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task DropAsync(Connection app)
    {
        // Twice is harmless.
        Interlocked.CompareExchange(ref _app, null, app);
        await app.DisposeAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _app, null) is { } app)
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }

        _gate.Dispose();
    }
}
