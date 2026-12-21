// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Pfc.Contracts;
using Pfc.Domain;
using Pfc.Show;

namespace Pfc.Server.Tests;

/// <summary>A clock the tests move by hand.</summary>
internal sealed class FakeTime : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    private readonly object _gate = new();

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    public void Advance(TimeSpan by)
    {
        lock (_gate)
        {
            _now += by;
        }
    }
}

internal static class TestService
{
    /// <summary>item-1 text (1 slide), item-2 song (V1, Chorus), item-3 reading (3 slides), same shape as the golden samples.</summary>
    public static CompiledService Create() => new(1, "Sample service",
    [
        new CompiledServiceItem("item-1", ServiceItemKind.TextSlides, "Welcome", null, [new Slide("T1", "Welcome placeholder")]),
        new CompiledServiceItem("item-2", ServiceItemKind.Song, "Sample song", null,
            [new Slide("V1", "First line of the slide\nSecond line of the slide"), new Slide("Chorus", "Placeholder chorus line")], 7),
        new CompiledServiceItem("item-3", ServiceItemKind.BiblePassage, "Sample reading", null,
            [new Slide("R1", "Placeholder verse one"), new Slide("R2", "Placeholder verse two"), new Slide("R3", "Placeholder verse three")]),
    ]);
}

/// <summary>HttpClient that pins the server certificate by SPKI hash (or captures it for the typed-code pairing flow).</summary>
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
        _client = new HttpClient(handler) { BaseAddress = baseAddress, Timeout = TimeSpan.FromSeconds(15) };
        if (token is not null)
        {
            _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
    }

    /// <summary>SPKI hash of the certificate presented by the server in the last handshake.</summary>
    public string? ObservedSpki { get; private set; }

    public async Task<(HttpStatusCode Status, string Body, HttpResponseMessage Response)> PostAsync<T>(string path, T? body, JsonTypeInfo<T> info) where T : class
    {
        using var content = body is null ? null : new StringContent(JsonSerializer.Serialize(body, info), Encoding.UTF8, "application/json");
        HttpResponseMessage r = await _client.PostAsync(path, content);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(), r);
    }

    public async Task<(HttpStatusCode Status, string Body)> PostRawAsync(string path, string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        HttpResponseMessage r = await _client.PostAsync(path, content);
        return (r.StatusCode, await r.Content.ReadAsStringAsync());
    }

    public async Task<(HttpStatusCode Status, string Body)> GetAsync(string path)
    {
        HttpResponseMessage r = await _client.GetAsync(path);
        return (r.StatusCode, await r.Content.ReadAsStringAsync());
    }

    public void Dispose() => _client.Dispose();
}

internal sealed record Paired(string Token, string DeviceId, string Role);

/// <summary>The phone's side of the pairing handshake: nonces, the SAS commitment and the check code.</summary>
internal sealed class Phone
{
    public Phone(string name = "Phone", string platform = Platforms.Android)
    {
        Name = name;
        Platform = platform;
    }

    public string Name { get; }
    public string Platform { get; }
    public string ClientNonce { get; } = PairingProof.NewNonce();
    public string SasNonce { get; } = PairingProof.NewSasNonce();

    public PairStartRequest StartRequest
    {
        get
        {
            PairingProof.TryDecode(SasNonce, out byte[] n);
            return new PairStartRequest(Name, Platform, ClientNonce, PairingProof.ComputeSasCommitment(n));
        }
    }

    public PairCompleteRequest Complete(string pairingId, string code) => new(pairingId, code, SasNonce);

    /// <summary>The check code the phone shows, from what it observed.</summary>
    public string CheckCode(string code, PairStartResponse response, string observedSpki)
    {
        PairingProof.TryDecode(ClientNonce, out byte[] cn);
        PairingProof.TryDecode(SasNonce, out byte[] sn);
        PairingProof.TryDecode(response.ServerNonce, out byte[] srv);
        PairingProof.TryDecode(observedSpki, out byte[] spki);
        return PairingProof.ComputeSas(code, cn, sn, srv, spki, DeviceNames.Sanitize(Name));
    }
}

/// <summary>A running server on 127.0.0.1 with an ephemeral port, a fake clock and an in-memory device store.</summary>
internal sealed class ServerFixture : IAsyncDisposable
{
    private readonly string _dataDir;

    private readonly bool _keepData;

    private ServerFixture(string dataDir, bool keepData)
    {
        _dataDir = dataDir;
        _keepData = keepData;
    }

    public FakeTime Time { get; } = new();
    public ShowController Show { get; } = new();
    public InMemoryRemoteDeviceStore Store { get; } = new();
    public RemoteServer Server { get; private set; } = null!;
    public Uri BaseUri => new($"https://127.0.0.1:{Server.Endpoint!.Port}");
    public string Spki => Server.SpkiHash!;
    public string DataDir => _dataDir;

    public static async Task<ServerFixture> StartAsync(Action<RemoteServerOptions>? configure = null, CompiledService? service = null, string? dataDir = null,
        Func<IRemoteDeviceStore, IRemoteDeviceStore>? wrapStore = null)
    {
        var f = new ServerFixture(dataDir ?? Path.Combine(Path.GetTempPath(), "pfc-server-tests-" + Guid.NewGuid().ToString("N")), dataDir is not null);
        var options = new RemoteServerOptions { Port = 0, DataDirectory = f._dataDir, TimeProvider = f.Time, ServerName = "Test server", AllowUnapprovedPairing = true };
        configure?.Invoke(options);
        f.Server = new RemoteServer(options, f.Show, wrapStore?.Invoke(f.Store) ?? f.Store);
        f.Show.Execute(new ServiceLoad(service ?? TestService.Create()), CommandOrigin.System);
        await f.Server.StartAsync();
        return f;
    }

    public PinnedHttp Http(string? token = null, string? pin = "") => new(BaseUri, pin == string.Empty ? Spki : pin, token);

    /// <summary>The designed typed-code flow: start (capture the SPKI), verify the proof with the code, pin, complete.</summary>
    public async Task<Paired> PairAsync(string deviceName = "Test phone", string role = Roles.Remote)
    {
        PairingOffer offer = Server.BeginPairing(role);
        return await PairWithCodeAsync(offer.Code, deviceName);
    }

    public async Task<Paired> PairWithCodeAsync(string code, string deviceName = "Test phone")
    {
        var phone = new Phone(deviceName);
        using var capture = Http(pin: null);
        var start = await capture.PostAsync(ApiPaths.PairStart, phone.StartRequest, PfcJsonContext.Default.PairStartRequest);
        Assert.Equal(HttpStatusCode.OK, start.Status);
        PairStartResponse sr = JsonSerializer.Deserialize(start.Body, PfcJsonContext.Default.PairStartResponse)!;
        Assert.True(PairingProof.Verify(code, phone.ClientNonce, sr.SpkiHash, sr.Proof), "proof must verify with the code");
        Assert.True(PairingProof.HashesEqual(sr.SpkiHash, capture.ObservedSpki!), "announced SPKI must be the presented certificate");
        using var pinned = Http(pin: sr.SpkiHash);
        var complete = await pinned.PostAsync(ApiPaths.PairComplete, phone.Complete(sr.PairingId, code), PfcJsonContext.Default.PairCompleteRequest);
        Assert.Equal(HttpStatusCode.OK, complete.Status);
        PairCompleteResponse cr = JsonSerializer.Deserialize(complete.Body, PfcJsonContext.Default.PairCompleteResponse)!;
        return new Paired(cr.Token, cr.DeviceId, cr.Role);
    }

    public async Task<TestSocket> ConnectAsync(Paired device, bool headerToken = false, string? pin = "")
    {
        var socket = await TestSocket.OpenAsync(BaseUri, (pin == string.Empty ? Spki : pin)!, headerToken ? device.Token : null);
        await socket.HelloAsync(headerToken ? null : device.Token);
        return socket;
    }

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        Show.Dispose();
        try
        {
            if (!_keepData)
            {
                Directory.Delete(_dataDir, true);
            }
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>A pinned ClientWebSocket speaking the contract.</summary>
internal sealed class TestSocket : IAsyncDisposable
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly ClientWebSocket _ws;
    private int _request;

    private TestSocket(ClientWebSocket ws) => _ws = ws;

    public WelcomeMessage? Welcome { get; private set; }
    public SnapshotMessage? Snapshot { get; private set; }
    public List<string> RawLog { get; } = [];

    /// <summary>Messages that <see cref="CommandAsync"/> read while waiting for its result.</summary>
    public List<ServerMessage> Skipped { get; } = [];
    public WebSocketCloseStatus? CloseStatus => _ws.CloseStatus;
    public string? CloseDescription => _ws.CloseStatusDescription;
    public WebSocketState State => _ws.State;

    public static async Task<TestSocket> OpenAsync(Uri baseUri, string pinnedSpki, string? bearer)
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
        if (bearer is not null)
        {
            ws.Options.SetRequestHeader("Authorization", "Bearer " + bearer);
        }

        using var cts = new CancellationTokenSource(Timeout);
        var uri = new UriBuilder(baseUri) { Scheme = "wss", Path = ApiPaths.WebSocket }.Uri;
        await ws.ConnectAsync(uri, cts.Token);
        return new TestSocket(ws);
    }

    /// <summary>Sends hello and reads welcome, snapshot and the first clients message.</summary>
    public async Task HelloAsync(string? token, int apiVersion = ContractConstants.ApiVersion)
    {
        await SendAsync(new HelloMessage(apiVersion, "Test phone", token));
        Welcome = await NextAsync<WelcomeMessage>();
        Snapshot = await NextAsync<SnapshotMessage>();
        await WaitForAsync<ClientsMessage>();
    }

    public string NewRequestId() => "req-" + Interlocked.Increment(ref _request).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public Task SendAsync(ClientMessage message) => SendRawAsync(PfcJson.SerializeToUtf8(message));

    public async Task SendRawAsync(byte[] bytes)
    {
        using var cts = new CancellationTokenSource(Timeout);
        await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, cts.Token);
    }

    /// <summary>Reads the next message; null when the server closed the socket.</summary>
    public async Task<ServerMessage?> ReceiveAsync()
    {
        (string? json, ServerMessage? message) = await ReceiveRawAsync();
        return json is null ? null : message;
    }

    public async Task<(string? Json, ServerMessage? Message)> ReceiveRawAsync()
    {
        var buffer = new byte[64 * 1024];
        int length = 0;
        using var cts = new CancellationTokenSource(Timeout);
        while (true)
        {
            ValueWebSocketReceiveResult r = await _ws.ReceiveAsync(buffer.AsMemory(length), cts.Token);
            if (r.MessageType == WebSocketMessageType.Close)
            {
                if (_ws.State == WebSocketState.CloseReceived)
                {
                    using var closeCts = new CancellationTokenSource(Timeout);
                    await _ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, closeCts.Token);
                }

                return (null, null);
            }

            length += r.Count;
            if (r.EndOfMessage)
            {
                break;
            }
        }

        string json = Encoding.UTF8.GetString(buffer, 0, length);
        RawLog.Add(json);
        return (json, PfcJson.DeserializeServer(json));
    }

    /// <summary>The next message must be a <typeparamref name="T"/>.</summary>
    public async Task<T> NextAsync<T>() where T : ServerMessage
    {
        ServerMessage? m = await ReceiveAsync();
        return Assert.IsType<T>(m);
    }

    /// <summary>Skips other messages until a <typeparamref name="T"/> satisfying the predicate arrives.</summary>
    public async Task<T> WaitForAsync<T>(Func<T, bool>? predicate = null) where T : ServerMessage
    {
        while (true)
        {
            ServerMessage? m = await ReceiveAsync();
            Assert.NotNull(m);
            if (m is T t && (predicate is null || predicate(t)))
            {
                return t;
            }
        }
    }

    /// <summary>Sends a command and returns its result (other messages are skipped but kept in <see cref="RawLog"/>).</summary>
    public async Task<ResultMessage> CommandAsync(CommandMessage command)
    {
        await SendAsync(command);
        while (true)
        {
            ServerMessage? m = await ReceiveAsync();
            Assert.NotNull(m);
            if (m is ResultMessage r && r.RequestId == command.RequestId)
            {
                return r;
            }

            Skipped.Add(m);
        }
    }

    /// <summary>
    /// Sends a command and reads until both its result and a message satisfying <paramref name="also"/> arrived, in
    /// either order (the event of a command and its result are not ordered).
    /// </summary>
    public async Task<(ResultMessage Result, string AlsoJson, ServerMessage Also)> CommandAndAsync(CommandMessage command, Func<ServerMessage, bool> also)
    {
        await SendAsync(command);
        ResultMessage? result = null;
        string? alsoJson = null;
        ServerMessage? alsoMessage = null;
        while (result is null || alsoMessage is null)
        {
            (string? json, ServerMessage? m) = await ReceiveRawAsync();
            Assert.NotNull(m);
            if (m is ResultMessage r && r.RequestId == command.RequestId)
            {
                result = r;
            }
            else if (alsoMessage is null && also(m))
            {
                alsoJson = json;
                alsoMessage = m;
            }
        }

        return (result, alsoJson!, alsoMessage);
    }

    public async Task CloseAsync()
    {
        if (_ws.State == WebSocketState.Open)
        {
            using var cts = new CancellationTokenSource(Timeout);
            await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, null, cts.Token);
        }
    }

    public ValueTask DisposeAsync()
    {
        _ws.Dispose();
        return ValueTask.CompletedTask;
    }
}

internal static class Golden
{
    public static string Dir()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            string candidate = Path.Combine(dir, "schema", "contracts", "golden");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = Path.GetDirectoryName(dir);
        }

        throw new DirectoryNotFoundException("schema/contracts/golden not found above " + AppContext.BaseDirectory);
    }

    public static JsonNode Load(string file) => JsonNode.Parse(File.ReadAllText(Path.Combine(Dir(), file)))!;

    /// <summary>
    /// The produced JSON has the same shape as the golden file: same property names at every level, same value kinds;
    /// arrays are compared by their first element (an empty array matches anything).
    /// </summary>
    public static void AssertSameShape(string goldenFile, string actualJson, params string[] allowedExtraProperties)
    {
        JsonNode golden = Load(goldenFile);
        JsonNode actual = JsonNode.Parse(actualJson)!;
        AssertShape(golden, actual, goldenFile + " $", allowedExtraProperties);
    }

    private static void AssertShape(JsonNode? g, JsonNode? a, string path, string[] extras)
    {
        switch (g)
        {
            case JsonObject go:
                var ao = Assert.IsType<JsonObject>(a);
                Assert.True(go.Select(p => p.Key).Order(StringComparer.Ordinal).SequenceEqual(ao.Select(p => p.Key).Where(k => go.ContainsKey(k) || !extras.Contains(k)).Order(StringComparer.Ordinal)),
                    $"{path}: property names differ. golden=[{string.Join(",", go.Select(p => p.Key))}] actual=[{string.Join(",", ao.Select(p => p.Key))}]");
                foreach ((string key, JsonNode? value) in go)
                {
                    AssertShape(value, ao[key], path + "." + key, extras);
                }

                break;
            case JsonArray ga:
                var aa = Assert.IsType<JsonArray>(a);
                if (ga.Count > 0 && aa.Count > 0)
                {
                    AssertShape(ga[0], aa[0], path + "[0]", extras);
                }

                break;
            case JsonValue gv:
                var av = Assert.IsAssignableFrom<JsonValue>(a);
                Assert.True(gv.GetValueKind() == av.GetValueKind(), $"{path}: value kind {gv.GetValueKind()} vs {av.GetValueKind()}");
                break;
            default:
                Assert.Fail(path + ": unexpected null in golden file");
                break;
        }
    }
}
