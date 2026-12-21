// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Pfc.App;
using Pfc.Contracts;
using Pfc.Engine.Client;
using Pfc.Server;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Pfc.App.Tests;

/// <summary>A fact that is skipped, with a clear message, only when pfc-engine truly cannot be found.</summary>
public sealed class EngineFactAttribute : FactAttribute
{
    public EngineFactAttribute()
    {
        if (BinaryLocator.FindEngine() is null)
        {
            Skip = "pfc-engine was not found. Run 'cargo build --release -p pfc-engine' in src/native or set PFC_ENGINE_BIN.";
        }
        else if (BinaryLocator.FindGateway() is null)
        {
            Skip = "Pfc.NdiGateway was not found next to the tests or via PFC_GATEWAY_BIN.";
        }
    }
}

internal static class Wait
{
    /// <summary>Polls a condition every 20 ms until it holds; fails with <paramref name="what"/> after the timeout. No fixed sleeps as synchronisation.</summary>
    public static async Task UntilAsync(Func<bool> condition, string what, TimeSpan? timeout = null)
    {
        TimeSpan limit = timeout ?? TimeSpan.FromSeconds(20);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed < limit)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(20);
        }

        Assert.Fail($"Timed out after {limit.TotalSeconds:0.#} s waiting for: {what}");
    }
}

/// <summary>A copy of one preview frame (premultiplied BGRA).</summary>
internal sealed record Shot(int Width, int Height, byte[] Pixels, bool HasAlpha)
{
    public (byte B, byte G, byte R, byte A) At(int x, int y)
    {
        int i = ((y * Width) + x) * 4;
        return (Pixels[i], Pixels[i + 1], Pixels[i + 2], Pixels[i + 3]);
    }

    public string Hash => Convert.ToHexString(SHA256.HashData(Pixels));

    /// <summary>Pixels whose colour is not black.</summary>
    public int NonBlack
    {
        get
        {
            int n = 0;
            for (int i = 0; i < Pixels.Length; i += 4)
            {
                if ((Pixels[i] | Pixels[i + 1] | Pixels[i + 2]) != 0)
                {
                    n++;
                }
            }

            return n;
        }
    }

    /// <summary>Pixels with a non-zero alpha.</summary>
    public int Visible
    {
        get
        {
            int n = 0;
            for (int i = 3; i < Pixels.Length; i += 4)
            {
                if (Pixels[i] != 0)
                {
                    n++;
                }
            }

            return n;
        }
    }

    /// <summary>True when no colour channel exceeds alpha (the premultiplied invariant).</summary>
    public bool IsPremultiplied
    {
        get
        {
            for (int i = 0; i < Pixels.Length; i += 4)
            {
                if (Pixels[i] > Pixels[i + 3] || Pixels[i + 1] > Pixels[i + 3] || Pixels[i + 2] > Pixels[i + 3])
                {
                    return false;
                }
            }

            return true;
        }
    }
}

internal static class Previews
{
    /// <summary>The newest frame of a preview, or null when there is none yet.</summary>
    public static Shot? Newest(PfcApplication app, PreviewKind kind)
    {
        if (!app.Preview.TryGetSize(kind, out int w, out int h))
        {
            return null;
        }

        var buffer = new byte[w * h * 4];
        return app.Preview.TryCopyNewest(kind, -1, buffer, out PreviewFrame f) ? new Shot(f.Width, f.Height, buffer, f.HasAlpha) : null;
    }

    /// <summary>Waits until the newest frame satisfies the condition and returns it.</summary>
    public static async Task<Shot> UntilAsync(PfcApplication app, PreviewKind kind, Func<Shot, bool> condition, string what, TimeSpan? timeout = null)
    {
        Shot? hit = null;
        await Wait.UntilAsync(() =>
        {
            Shot? s = Newest(app, kind);
            if (s is not null && condition(s))
            {
                hit = s;
                return true;
            }

            return false;
        }, what, timeout);
        return hit!;
    }
}

/// <summary>A running application on loopback with a seeded library, the real engine and dry-run gateways.</summary>
internal sealed class AppFixture : IAsyncDisposable
{
    private readonly string _dir;

    private AppFixture(string dir) => _dir = dir;

    public PfcApplication App { get; private set; } = null!;

    public DemoContent.SeedResult Seed { get; private set; } = null!;

    public List<PairingRequest> PairingRequests { get; } = [];

    public bool Allow { get; set; } = true;

    public static async Task<AppFixture> StartAsync(Action<PfcApplicationOptions, AppFixture>? tweak = null, bool seed = true, Func<PfcApplicationOptions, PfcApplicationOptions>? with = null)
    {
        string dir = Path.Combine(Path.GetTempPath(), "pfc-app-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var f = new AppFixture(dir);
        string lib = Path.Combine(dir, "library.db");
        using (Pfc.Storage.LibraryDatabase db = await Pfc.Storage.LibraryDatabase.OpenAsync(lib))
        {
            if (seed)
            {
                f.Seed = await DemoContent.SeedAsync(db);
                await db.Settings.SetAsync(AppSettings.LastServiceId, f.Seed.ServiceId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        var options = new PfcApplicationOptions
        {
            LibraryPath = lib,
            OutputSettings = new AppOutputSettings(AudienceScreenEnabled: false),
            GatewayDryRun = true,
            BindAddress = IPAddress.Loopback,
            Port = 0,
            AdvertiseMdns = false,
            PairingApprover = (request, _) =>
            {
                lock (f.PairingRequests)
                {
                    f.PairingRequests.Add(request);
                }

                return ValueTask.FromResult(f.Allow);
            },
        };
        if (with is not null)
        {
            options = with(options);
        }

        tweak?.Invoke(options, f);
        f.App = await PfcApplication.StartAsync(options);
        return f;
    }

    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    public Uri BaseUri => new($"https://127.0.0.1:{App.Server!.Endpoint!.Port}");

    /// <summary>The typed-code flow over the real HTTPS API: start (capture the SPKI), verify the proof, pin, complete.</summary>
    public async Task<(HttpStatusCode Status, string Token, string DeviceId)> PairAsync(string deviceName = "Test phone", string role = Roles.Remote)
    {
        Pfc.Server.PairingOffer offer = App.BeginPairing(role);
        string nonce = PairingProof.NewNonce();
        string sasNonce = PairingProof.NewSasNonce();
        PairingProof.TryDecode(sasNonce, out byte[] sasBytes);
        using var capture = new PinnedHttp(BaseUri, null);
        (HttpStatusCode startStatus, string startBody) = await capture.PostAsync(ApiPaths.PairStart, new PairStartRequest(deviceName, Platforms.Android, nonce, PairingProof.ComputeSasCommitment(sasBytes)), PfcJsonContext.Default.PairStartRequest);
        Assert.Equal(HttpStatusCode.OK, startStatus);
        PairStartResponse sr = JsonSerializer.Deserialize(startBody, PfcJsonContext.Default.PairStartResponse)!;
        Assert.True(PairingProof.Verify(offer.Code, nonce, sr.SpkiHash, sr.Proof), "the proof must verify with the code");
        Assert.True(PairingProof.HashesEqual(sr.SpkiHash, capture.ObservedSpki!), "the announced SPKI must be the presented certificate");
        using var pinned = new PinnedHttp(BaseUri, sr.SpkiHash);
        (HttpStatusCode status, string body) = await pinned.PostAsync(ApiPaths.PairComplete, new PairCompleteRequest(sr.PairingId, offer.Code, sasNonce), PfcJsonContext.Default.PairCompleteRequest);
        if (status != HttpStatusCode.OK)
        {
            return (status, string.Empty, string.Empty);
        }

        PairCompleteResponse cr = JsonSerializer.Deserialize(body, PfcJsonContext.Default.PairCompleteResponse)!;
        return (status, cr.Token, cr.DeviceId);
    }

    public async Task<TestSocket> ConnectAsync(string token)
    {
        TestSocket socket = await TestSocket.OpenAsync(BaseUri, App.Server!.SpkiHash!);
        await socket.HelloAsync(token);
        return socket;
    }
}

internal sealed class PinnedHttp : IDisposable
{
    private readonly HttpClient _client;

    public PinnedHttp(Uri baseAddress, string? pinnedSpki, string? token = null)
    {
        var handler = new SocketsHttpHandler();
        handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, _) =>
        {
            if (cert is null)
            {
                return false;
            }

            using var c2 = new X509Certificate2(cert);
            string hash = Convert.ToBase64String(PairingProof.ComputeSpkiHash(c2));
            ObservedSpki = hash;
            return pinnedSpki is null || PairingProof.HashesEqual(hash, pinnedSpki);
        };
        _client = new HttpClient(handler) { BaseAddress = baseAddress, Timeout = TimeSpan.FromSeconds(30) };
        if (token is not null)
        {
            _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
    }

    public string? ObservedSpki { get; private set; }

    public async Task<(HttpStatusCode, string)> PostAsync<T>(string path, T body, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
    {
        using var content = new StringContent(JsonSerializer.Serialize(body, info), Encoding.UTF8, "application/json");
        HttpResponseMessage r = await _client.PostAsync(path, content);
        return (r.StatusCode, await r.Content.ReadAsStringAsync());
    }

    public void Dispose() => _client.Dispose();
}

/// <summary>A pinned WebSocket speaking the contract.</summary>
internal sealed class TestSocket : IAsyncDisposable
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private readonly ClientWebSocket _ws;
    private int _request;

    private TestSocket(ClientWebSocket ws) => _ws = ws;

    public SnapshotMessage Snapshot { get; private set; } = null!;

    public static async Task<TestSocket> OpenAsync(Uri baseUri, string pinnedSpki)
    {
        var ws = new ClientWebSocket();
        ws.Options.AddSubProtocol(ContractConstants.WebSocketSubProtocol);
        ws.Options.RemoteCertificateValidationCallback = (_, cert, _, _) =>
        {
            if (cert is null)
            {
                return false;
            }

            using var c2 = new X509Certificate2(cert);
            return PairingProof.HashesEqual(Convert.ToBase64String(PairingProof.ComputeSpkiHash(c2)), pinnedSpki);
        };
        using var cts = new CancellationTokenSource(Timeout);
        var uri = new UriBuilder(baseUri) { Scheme = "wss", Path = ApiPaths.WebSocket }.Uri;
        await ws.ConnectAsync(uri, cts.Token);
        return new TestSocket(ws);
    }

    public async Task HelloAsync(string token)
    {
        await SendAsync(new HelloMessage(ContractConstants.ApiVersion, "Test phone", token));
        Assert.IsType<WelcomeMessage>(await ReceiveAsync());
        Snapshot = Assert.IsType<SnapshotMessage>(await ReceiveAsync());
    }

    public string NewRequestId() => "req-" + Interlocked.Increment(ref _request).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public async Task SendAsync(ClientMessage message)
    {
        using var cts = new CancellationTokenSource(Timeout);
        await _ws.SendAsync(PfcJson.SerializeToUtf8(message), WebSocketMessageType.Text, true, cts.Token);
    }

    public async Task<ServerMessage?> ReceiveAsync()
    {
        var buffer = new byte[64 * 1024];
        int length = 0;
        using var cts = new CancellationTokenSource(Timeout);
        while (true)
        {
            ValueWebSocketReceiveResult r = await _ws.ReceiveAsync(buffer.AsMemory(length), cts.Token);
            if (r.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            length += r.Count;
            if (r.EndOfMessage)
            {
                break;
            }
        }

        return PfcJson.DeserializeServer(Encoding.UTF8.GetString(buffer, 0, length));
    }

    /// <summary>Sends a command and reads until its result and the event it caused (if <paramref name="alsoEvent"/> is set) arrived.</summary>
    public async Task<(ResultMessage Result, EventMessage? Event)> CommandAsync(CommandMessage command, Func<EventMessage, bool>? alsoEvent = null)
    {
        await SendAsync(command);
        ResultMessage? result = null;
        EventMessage? ev = null;
        while (result is null || (alsoEvent is not null && ev is null))
        {
            ServerMessage? m = await ReceiveAsync();
            Assert.NotNull(m);
            if (m is ResultMessage r && r.RequestId == command.RequestId)
            {
                result = r;
            }
            else if (m is EventMessage e && alsoEvent is not null && alsoEvent(e))
            {
                ev = e;
            }
        }

        return (result, ev);
    }

    public async ValueTask DisposeAsync()
    {
        if (_ws.State == WebSocketState.Open)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, null, cts.Token);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
            {
            }
        }

        _ws.Dispose();
    }
}
