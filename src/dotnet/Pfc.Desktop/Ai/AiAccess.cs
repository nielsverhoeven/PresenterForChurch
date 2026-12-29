// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Pfc.Desktop.Services;
using Pfc.Storage;

namespace Pfc.Desktop.Ai;

/// <summary>The last thing an AI tool did.</summary>
/// <param name="Client">Name of the AI tool.</param>
/// <param name="ToolTitle">Title of the tool it used (English).</param>
/// <param name="Succeeded">False when it was refused or failed.</param>
/// <param name="At">When.</param>
public sealed record AiActivity(string Client, string ToolTitle, bool Succeeded, DateTimeOffset At);

/// <summary>
/// The application's side of the connection with AI tools: listens on <see cref="AiPipe"/> while the operator allows it, and runs
/// the tools. Switching it off ends every connection at once.
/// </summary>
public sealed class AiAccess : IDisposable
{
    private readonly IReadOnlyDictionary<string, McpServerTool> _tools;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly List<Session> _sessions = [];
    private CancellationTokenSource? _stop;

    private sealed class Session
    {
        public string? Client { get; set; }
    }

    /// <summary>Creates the access; nothing listens until <see cref="Start"/>.</summary>
    public AiAccess(DesktopTools tools, TimeProvider? time = null)
    {
        _tools = AiToolCatalog.Create(tools);
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The name of the pipe (tests use their own).</summary>
    public string PipeName { get; set; } = AiPipe.Name;

    /// <summary>True while AI tools can connect.</summary>
    public bool IsRunning { get; private set; }

    /// <summary>True when another copy of the application already listens for this user.</summary>
    public bool IsTaken { get; private set; }

    /// <summary>The AI tools that are connected now, each once.</summary>
    public IReadOnlyList<string> Clients
    {
        get { lock (_gate) { return [.. _sessions.Select(s => s.Client).OfType<string>().Distinct(StringComparer.Ordinal)]; } }
    }

    /// <summary>The last thing an AI tool did, or null.</summary>
    public AiActivity? LastActivity { get; private set; }

    /// <summary>Raised (from any thread) when something above changed.</summary>
    public event Action? Changed;

    /// <summary>Starts listening; does nothing when it does already.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_stop is null)
            {
                _stop = new CancellationTokenSource();
                Listening = ListenAsync(Listening, _stop.Token);
            }
        }
    }

    /// <summary>Stops listening and ends every connection.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _stop?.Cancel();
            _stop?.Dispose();
            _stop = null;
            IsRunning = IsTaken = false;
        }

        Changed?.Invoke();
    }

    /// <summary>Ends when nothing listens and no connection is left (after <see cref="Stop"/>).</summary>
    internal Task Listening { get; private set; } = Task.CompletedTask;

    /// <inheritdoc />
    public void Dispose()
    {
        Stop();
        // The pipe must be gone before the program is, or its file stays behind outside Windows.
        Listening.Wait(TimeSpan.FromSeconds(2));
    }

    private async Task ListenAsync(Task previous, CancellationToken ct)
    {
        // Off and on again: the pipe of the first time must be gone, or its name looks taken.
        await previous.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        var connections = new List<Task>();
        NamedPipeServerStream? pipe = null;
        try
        {
            pipe = await AiPipe.ListenFirstAsync(PipeName, ct).ConfigureAwait(false);
            Report(running: true, ct);
            while (true)
            {
                bool arrived = true;
                try
                {
                    await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    // A program that connected and was gone again before we looked. The others can still come.
                    arrived = false;
                    await Task.Delay(50, ct).ConfigureAwait(false);
                }

                NamedPipeServerStream connected = pipe;
                // The next end is there before this one can go away, so the name is never free for another program.
                pipe = AiPipe.Listen(PipeName, first: false);
                connections.RemoveAll(c => c.IsCompleted);
                if (arrived)
                {
                    connections.Add(ServeAsync(connected, ct));
                }
                else
                {
                    await connected.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            if (!ct.IsCancellationRequested)
            {
                AppLog.Write("AI tools: cannot listen: " + ex.Message);
                Report(running: false, ct);
            }
        }
        finally
        {
            if (pipe is not null)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
            }

            // Their pipes are closed by now; a call that hangs must not keep the next start waiting.
            await Task.WhenAny(Task.WhenAll(connections), LimitAsync()).ConfigureAwait(false);
        }
    }

    private static async Task LimitAsync() => await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

    private static void Close(NamedPipeServerStream pipe)
    {
        try
        {
            if (OperatingSystem.IsWindows() && pipe.IsConnected)
            {
                // Frees the name also while the other side still holds its end.
                pipe.Disconnect();
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            // Closed by the other side at the same moment.
        }

        pipe.Dispose();
    }

    private void Report(bool running, CancellationToken ct)
    {
        lock (_gate)
        {
            if (ct.IsCancellationRequested)
            {
                return;
            }

            IsRunning = running;
            IsTaken = !running;
        }

        Changed?.Invoke();
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        var session = new Session();
        lock (_gate)
        {
            _sessions.Add(session);
        }

        using CancellationTokenRegistration closing = ct.Register(() => Close(pipe));
        try
        {
            var transport = new StreamServerTransport(pipe, pipe, AiToolCatalog.ServerName);
            await using (transport.ConfigureAwait(false))
            {
                McpServer server = McpServer.Create(transport, Options(session, ct));
                await using (server.ConfigureAwait(false))
                {
                    await server.RunAsync(ct).ConfigureAwait(false);
                }
            }
        }
#pragma warning disable CA1031 // a connection that breaks must never reach the application
        catch (Exception ex)
#pragma warning restore CA1031
        {
            if (!ct.IsCancellationRequested)
            {
                AppLog.Write("AI tools: connection ended: " + ex.Message);
            }
        }
        finally
        {
            Close(pipe);
            lock (_gate)
            {
                _sessions.Remove(session);
            }

            Changed?.Invoke();
        }
    }

    private McpServerOptions Options(Session session, CancellationToken stopped) => new()
    {
        ServerInfo = AiToolCatalog.ServerInfo,
        ServerInstructions = AiToolCatalog.Instructions,
        Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
        Handlers = new McpServerHandlers
        {
            ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult { Tools = [.. _tools.Values.Select(t => t.ProtocolTool)] }),
            CallToolHandler = async (request, ct) =>
            {
                session.Client = NameOf(request.Server.ClientInfo);
                return await RunAsync(request, session.Client, stopped, ct).ConfigureAwait(false);
            },
        },
    };

    private async Task<CallToolResult> RunAsync(RequestContext<CallToolRequestParams> request, string client, CancellationToken stopped, CancellationToken ct)
    {
        string name = request.Params.Name;
        if (!_tools.TryGetValue(name, out McpServerTool? tool))
        {
            return AiToolCatalog.Problem($"There is no tool \"{name}\".");
        }

        CallToolResult result;
        try
        {
            // Switched off between the call and now: nothing is done any more.
            stopped.ThrowIfCancellationRequested();
            result = await tool.InvokeAsync(request, ct).ConfigureAwait(false);
        }
        catch (McpException ex)
        {
            result = AiToolCatalog.Problem(ex.Message);
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException)
        {
            result = AiToolCatalog.Problem("An argument is missing or not in the right form. " + Choices(tool.ProtocolTool)
                + "Numbers are written without quotes and dates as yyyy-MM-dd; the description of the tool names every argument.");
        }
        catch (Exception ex) when (ex is StorageException or SqliteException or IOException or UnauthorizedAccessException)
        {
            AppLog.Write($"AI tools: {name} failed: {ex}");
            result = AiToolCatalog.Problem("Presenter for Church could not do this: " + ex.Message);
        }

        bool ok = result.IsError != true;
        if (tool.ProtocolTool.Annotations?.ReadOnlyHint != true)
        {
            // The name only: the log never holds lyrics or other content.
            AppLog.Write($"AI tools: {client}: {name}: {(ok ? "done" : "refused")}");
        }

        LastActivity = new AiActivity(client, tool.ProtocolTool.Title ?? name, ok, _time.GetUtcNow());
        Changed?.Invoke();
        return result;
    }

    private static string Choices(Tool tool)
    {
        JsonElement schema = tool.InputSchema;
        string required = schema.TryGetProperty("required", out JsonElement names) ? $"Required: {string.Join(", ", names.EnumerateArray())}. " : string.Empty;
        return required + (schema.TryGetProperty("properties", out JsonElement properties)
            ? string.Concat(properties.EnumerateObject()
                .Where(p => p.Value.TryGetProperty("enum", out _))
                .Select(p => $"{p.Name} is one of: {string.Join(", ", p.Value.GetProperty("enum").EnumerateArray())}. "))
            : string.Empty);
    }

    private static string NameOf(Implementation? client)
    {
        string name = client?.Title is { Length: > 0 } title ? title : client?.Name is { Length: > 0 } plain ? plain : "?";
        name = name switch { "claude-ai" => "Claude", "claude-code" => "Claude Code", _ => name };
        name = new string([.. name.Where(c => !char.IsControl(c))]);
        return name.Length > 40 ? name[..40] : name;
    }
}
