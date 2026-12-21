// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pfc.Contracts;

namespace Pfc.Remote.Core.Tests;

/// <summary>
/// A scriptable HTTPS/WSS server for the cases the real server never produces: a wrong proof, an announced key that is not
/// the certificate's key, a different protocol version, a socket that drops while a command is in flight.
/// </summary>
internal sealed class FakeServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private FakeServer(WebApplication app, X509Certificate2 certificate, int port)
    {
        _app = app;
        Certificate = certificate;
        Port = port;
        Spki = Convert.ToBase64String(PairingProof.ComputeSpkiHash(certificate));
    }

    public X509Certificate2 Certificate { get; }
    public int Port { get; }
    public string Spki { get; }
    public string Address => $"127.0.0.1:{Port}";

    /// <summary>Handler for <c>pair/start</c> and <c>pair/complete</c> (path decides); default 404.</summary>
    public static async Task<FakeServer> StartAsync(
        Func<HttpContext, string, Task>? http = null,
        Func<WebSocket, int, Task>? socket = null,
        int port = 0,
        X509Certificate2? certificate = null)
    {
        certificate ??= CreateCertificate();
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port, l =>
        {
            l.Protocols = HttpProtocols.Http1;
            l.UseHttps(certificate);
        }));
        WebApplication app = builder.Build();
        app.UseWebSockets();
        int connections = 0;
        app.Map(ApiPaths.WebSocket, async ctx =>
        {
            if (socket is null || !ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = 404;
                return;
            }

            using WebSocket ws = await ctx.WebSockets.AcceptWebSocketAsync(ContractConstants.WebSocketSubProtocol);
            await socket(ws, Interlocked.Increment(ref connections));
        });
        app.MapPost(ApiPaths.PairStart, ctx => http is null ? Results.NotFound().ExecuteAsync(ctx) : http(ctx, ApiPaths.PairStart));
        app.MapPost(ApiPaths.PairComplete, ctx => http is null ? Results.NotFound().ExecuteAsync(ctx) : http(ctx, ApiPaths.PairComplete));
        await app.StartAsync();
        string address = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features
            .Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!.Addresses.First();
        return new FakeServer(app, certificate, new Uri(address).Port);
    }

    public static X509Certificate2 CreateCertificate()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=fake-pfc", key, HashAlgorithmName.SHA256);
        using X509Certificate2 cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(1));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        Certificate.Dispose();
    }
}

/// <summary>Reads and writes contract messages on a server-side socket.</summary>
internal static class SocketIo
{
    public static async Task<ClientMessage?> ReadAsync(WebSocket ws, CancellationToken ct = default)
    {
        byte[] buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();
        ValueWebSocketReceiveResult r;
        do
        {
            r = await ws.ReceiveAsync(buffer.AsMemory(), ct);
            if (r.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            ms.Write(buffer, 0, r.Count);
        }
        while (!r.EndOfMessage);
        return PfcJson.DeserializeClient(ms.ToArray());
    }

    public static Task SendAsync(WebSocket ws, ServerMessage message, CancellationToken ct = default) =>
        ws.SendAsync(PfcJson.SerializeToUtf8(message), WebSocketMessageType.Text, true, ct);
}
