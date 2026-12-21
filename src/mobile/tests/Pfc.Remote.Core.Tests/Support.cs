// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Contracts;
using Pfc.Domain;
using Pfc.Server;
using Pfc.Show;

namespace Pfc.Remote.Core.Tests;

/// <summary>Invented placeholder content: 6 items, 14 slides.</summary>
internal static class DemoService
{
    public static CompiledService Create() => new(1, "Demo service",
    [
        Text("welcome", "Welcome", "Welcome placeholder"),
        Song("song-1", "Placeholder Song One", ("V1", "First placeholder line\nSecond placeholder line"), ("C", "Chorus placeholder line"),
            ("V2", "Third placeholder line"), ("C", "Chorus placeholder line")),
        new CompiledServiceItem("reading-1", ServiceItemKind.BiblePassage, "Placeholder Reading 1:1-4", null,
            [new Slide("R1", "1 Placeholder verse one."), new Slide("R2", "3 Placeholder verse three.")]),
        Song("song-2", "Placeholder Song Two", ("V1", "Lorem placeholder"), ("B", "Bridge placeholder"), ("C", "Closing placeholder")),
        Text("announcements", "Announcements", "Announcement one", "Announcement two", "Announcement three"),
        Text("blessing", "Blessing", "Blessing placeholder"),
    ]);

    public const int TotalSlides = 14;

    private static CompiledServiceItem Text(string id, string title, params string[] slides) =>
        new(id, ServiceItemKind.TextSlides, title, null, slides.Select((t, i) => new Slide($"T{i + 1}", t)).ToArray());

    private static CompiledServiceItem Song(string id, string title, params (string Label, string Text)[] slides) =>
        new(id, ServiceItemKind.Song, title, null, slides.Select(s => new Slide(s.Label, s.Text)).ToArray(), 1);
}

internal sealed class RecordingHaptics : IHaptics
{
    public int Successes { get; private set; }
    public int Failures { get; private set; }
    public void Success() => Successes++;
    public void Failure() => Failures++;
}

internal sealed class FakeDiscovery : IServiceDiscovery
{
    private readonly List<DiscoveredServer> _servers = [];
    public IReadOnlyList<DiscoveredServer> Servers => _servers;
    public bool Started { get; private set; }
    public event Action? Changed;
    public void StartSearching() => Started = true;
    public void StopSearching() => Started = false;
    public void Dispose()
    {
    }

    public void Add(DiscoveredServer s)
    {
        _servers.Add(s);
        Changed?.Invoke();
    }
}

internal sealed class RecordingKeepAwake : IKeepAwake
{
    public List<bool> Calls { get; } = [];
    public bool Current => Calls.Count > 0 && Calls[^1];
    public void SetKeepAwake(bool keepOn) => Calls.Add(keepOn);
}

/// <summary>The real <see cref="RemoteServer"/> on 127.0.0.1 with an ephemeral port and the demo service.</summary>
internal sealed class ServerRig : IAsyncDisposable
{
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "pfc-remote-tests-" + Guid.NewGuid().ToString("N"));
    private readonly InMemoryRemoteDeviceStore _store = new();
    private int _port;
    private Action<RemoteServerOptions>? _configure;

    public ShowController Show { get; } = new();
    public RemoteServer Server { get; private set; } = null!;
    public int Port => _port;
    public string Spki => Server.SpkiHash!;
    public static string Host => "127.0.0.1";
    public string Address => $"127.0.0.1:{_port}";
    public List<string> Connected { get; } = [];
    public int ConnectCount;

    public static async Task<ServerRig> StartAsync(Action<RemoteServerOptions>? configure = null)
    {
        var rig = new ServerRig { _configure = configure };
        rig.Show.Execute(new ServiceLoad(DemoService.Create()), CommandOrigin.System);
        await rig.BootAsync(0);
        return rig;
    }

    private async Task BootAsync(int port)
    {
        var options = new RemoteServerOptions { Port = port, DataDirectory = _dataDir, ServerName = "Test PfC", AllowUnapprovedPairing = true };
        _configure?.Invoke(options);
        Server = new RemoteServer(options, Show, _store);
        Server.ClientConnected += _ => Interlocked.Increment(ref ConnectCount);
        await Server.StartAsync();
        _port = Server.Endpoint!.Port;
    }

    /// <summary>Stops the server (dropping every socket) and starts a new one on the same port with the same certificate and devices.</summary>
    public async Task RestartAsync()
    {
        await Server.DisposeAsync();
        await BootAsync(_port);
    }

    public Task StopAsync() => Server.StopAsync();

    public PairingOffer Offer(string role = Roles.Remote) => Server.BeginPairing(role);

    public async Task<PairedServer> PairAsync(string name = "Test phone", string role = Roles.Remote)
    {
        PairingOffer offer = Offer(role);
        var client = new PairingClient(new DeviceIdentity(name, Platforms.Android));
        return await client.PairWithQrAsync(offer.QrPayload);
    }

    public static RemoteSession NewSession(string deviceName = "Test phone", RemoteConnectionOptions? options = null, ISecureStore? store = null) =>
        new(store ?? new InMemorySecureStore(), new DeviceIdentity(deviceName, Platforms.Android), _ => options ?? Fast());

    public static RemoteConnectionOptions Fast() => new()
    {
        PingInterval = TimeSpan.FromMilliseconds(200),
        IdleTimeout = TimeSpan.FromSeconds(5),
        ConnectTimeout = TimeSpan.FromSeconds(3),
    };

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        Show.Dispose();
        try
        {
            Directory.Delete(_dataDir, true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>
/// The dispatcher of the tests: runs the action at once, like <see cref="ImmediateDispatcher"/>, but one at a time under
/// <see cref="Gate"/>. A view model sets its properties one by one on the thread that delivers a state; a test that reads
/// under the same gate (<see cref="Wait.PropertyAsync{T}"/> does) never sees a half-applied state. In the app the UI thread
/// gives the same guarantee.
/// </summary>
internal sealed class TestDispatcher : IUiDispatcher
{
    public static readonly object Gate = new();

    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (Gate)
        {
            action();
        }
    }
}

internal static class Wait
{
    public static readonly TimeSpan Default = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Waits until a condition over several view models holds. Each view model applies a state change on
    /// its own subscription, so right after one of them has updated, another may still show the old state.
    /// </summary>
    public static async Task ForAsync(Func<bool> condition, string what, TimeSpan? timeout = null)
    {
        long deadline = Environment.TickCount64 + (long)(timeout ?? Default).TotalMilliseconds;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException($"Timed out waiting for: {what}");
            }

            await Task.Delay(5).ConfigureAwait(false);
        }
    }

    /// <summary>Waits until <paramref name="condition"/> holds, re-checking whenever <paramref name="changed"/> fires. No sleeping.</summary>
    public static async Task<T> UntilAsync<T>(Action<Action> subscribe, Action<Action> unsubscribe, Func<T> read, Func<T, bool> condition, TimeSpan? timeout = null, string? what = null)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check()
        {
            if (condition(read()))
            {
                tcs.TrySetResult();
            }
        }

        subscribe(Check);
        try
        {
            Check();
            using var cts = new CancellationTokenSource(timeout ?? Default);
            try
            {
                await tcs.Task.WaitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException($"Timed out waiting for: {what ?? "condition"}. Last value: {read()}");
            }

            return read();
        }
        finally
        {
            unsubscribe(Check);
        }
    }

    public static Task<RemoteState> StateAsync(RemoteSession session, Func<RemoteState, bool> condition, string? what = null, TimeSpan? timeout = null)
    {
        Action<RemoteState>? handler = null;
        return UntilAsync(
            check => { handler = _ => check(); session.StateChanged += handler; },
            _ => session.StateChanged -= handler,
            () => session.State, condition, timeout, what);
    }

    public static Task<RemoteState> ConnectedAsync(RemoteSession session) =>
        StateAsync(session, s => s.Status == ConnectionStatus.Connected && s.Synced, "connected and synced");

    public static async Task<T> PropertyAsync<T>(System.ComponentModel.INotifyPropertyChanged vm, Func<T> read, Func<T, bool> condition, string what)
    {
        System.ComponentModel.PropertyChangedEventHandler? handler = null;
        return await UntilAsync(
            check =>
            {
                // A session view model changes "Revision" last: evaluate there, never in the middle of an update.
                handler = (_, e) =>
                {
                    if (vm is not SessionViewModel || e.PropertyName == nameof(SessionViewModel.Revision))
                    {
                        check();
                    }
                };
                vm.PropertyChanged += handler;
            },
            _ => vm.PropertyChanged -= handler,
            () =>
            {
                // Under the gate of the test dispatcher: not in the middle of an update that is being applied.
                lock (TestDispatcher.Gate)
                {
                    return read();
                }
            },
            condition, null, what);
    }

    public static async Task ShowSeqAsync(ShowController show, long seq)
    {
        // The show is synchronous; this only documents intent.
        await Task.CompletedTask;
        Assert.Equal(seq, show.State.Seq);
    }
}

/// <summary>Percentiles of a sample, in milliseconds.</summary>
internal static class Stats
{
    public static double Percentile(IReadOnlyList<double> sorted, double p) =>
        sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)];
}

