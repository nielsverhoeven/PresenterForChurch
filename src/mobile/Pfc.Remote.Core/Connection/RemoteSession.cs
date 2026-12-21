// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Remote.Core;

/// <summary>
/// The app-level owner of the pairing and the current <see cref="RemoteConnection"/>: loads the stored pairing at start,
/// connects, forgets the pairing when the server revoked the device, and survives re-pairing. View models talk to this class
/// only, so they keep working when the underlying connection is replaced.
/// </summary>
public sealed class RemoteSession : IAsyncDisposable
{
    /// <summary>Key of the pairing in the <see cref="ISecureStore"/>.</summary>
    public const string StoreKey = "pfc.pairing";

    private readonly ISecureStore _store;
    private readonly DeviceIdentity _device;
    private readonly Func<PairedServer, RemoteConnectionOptions> _optionsFor;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private RemoteConnection? _connection;
    private PairedServer? _server;
    private RemoteState _state = new() { Status = ConnectionStatus.NotPaired };

    /// <summary>Creates a session.</summary>
    /// <param name="store">Where the pairing is kept.</param>
    /// <param name="device">This device's name (sent in <c>hello</c>).</param>
    /// <param name="optionsFor">Connection tunables per server; default options when null.</param>
    public RemoteSession(ISecureStore store, DeviceIdentity device, Func<PairedServer, RemoteConnectionOptions>? optionsFor = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(device);
        _store = store;
        _device = device;
        _optionsFor = optionsFor ?? (_ => new RemoteConnectionOptions());
    }

    /// <summary>The paired server, or null when this device is not paired.</summary>
    public PairedServer? Server => Volatile.Read(ref _server);

    /// <summary>The current state (<see cref="ConnectionStatus.NotPaired"/> without a pairing).</summary>
    public RemoteState State => Volatile.Read(ref _state);

    /// <summary>Raised after every state change, in order, on a pool thread.</summary>
    public event Action<RemoteState>? StateChanged;

    /// <summary>Raised when the pairing was added or removed (<see cref="Server"/> changed).</summary>
    public event Action? PairingChanged;

    /// <summary>Loads the stored pairing and connects. Returns false when there is none.</summary>
    public async Task<bool> RestoreAsync(CancellationToken cancellationToken = default)
    {
        string? json = await _store.GetAsync(StoreKey, cancellationToken).ConfigureAwait(false);
        if (!PairedServer.TryDeserialize(json, out PairedServer? server) || server is null)
        {
            if (json is not null)
            {
                await _store.RemoveAsync(StoreKey, cancellationToken).ConfigureAwait(false); // damaged: start clean
            }

            return false;
        }

        await ConnectAsync(server, persist: false, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Stores a new pairing and connects to it, replacing any current one.</summary>
    public Task UseAsync(PairedServer server, CancellationToken cancellationToken = default) =>
        ConnectAsync(server, persist: true, cancellationToken);

    /// <summary>Disconnects and deletes the stored pairing (token and pin).</summary>
    public async Task ForgetAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await DisposeConnectionAsync().ConfigureAwait(false);
            await _store.RemoveAsync(StoreKey, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _server, null);
            Publish(new RemoteState { Status = ConnectionStatus.NotPaired });
        }
        finally
        {
            _gate.Release();
        }

        PairingChanged?.Invoke();
    }

    /// <summary>
    /// The app returned to the foreground or the network changed: reconnect at once and take a fresh snapshot.
    /// No command from before is ever replayed.
    /// </summary>
    public void OnResume() => _connection?.ReconnectNow();

    /// <summary>Retries after <see cref="ConnectionStatus.CertificateRejected"/> or <see cref="ConnectionStatus.UnsupportedVersion"/> was fixed elsewhere.</summary>
    public void Retry() => _connection?.ReconnectNow();

    /// <inheritdoc cref="RemoteConnection.NextAsync"/>
    public Task<CommandOutcome> NextAsync(CancellationToken cancellationToken = default) => Run(c => c.NextAsync(cancellationToken));

    /// <inheritdoc cref="RemoteConnection.PreviousAsync"/>
    public Task<CommandOutcome> PreviousAsync(CancellationToken cancellationToken = default) => Run(c => c.PreviousAsync(cancellationToken));

    /// <inheritdoc cref="RemoteConnection.GotoSlideAsync"/>
    public Task<CommandOutcome> GotoSlideAsync(string itemId, int slideIndex, CancellationToken cancellationToken = default) =>
        Run(c => c.GotoSlideAsync(itemId, slideIndex, cancellationToken));

    /// <inheritdoc cref="RemoteConnection.GotoItemAsync"/>
    public Task<CommandOutcome> GotoItemAsync(string itemId, CancellationToken cancellationToken = default) =>
        Run(c => c.GotoItemAsync(itemId, cancellationToken));

    /// <inheritdoc cref="RemoteConnection.SetBlankAsync"/>
    public Task<CommandOutcome> SetBlankAsync(bool on, CancellationToken cancellationToken = default) =>
        Run(c => c.SetBlankAsync(on, cancellationToken));

    /// <inheritdoc cref="RemoteConnection.SetLogoAsync"/>
    public Task<CommandOutcome> SetLogoAsync(bool on, CancellationToken cancellationToken = default) =>
        Run(c => c.SetLogoAsync(on, cancellationToken));

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await DisposeConnectionAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private Task<CommandOutcome> Run(Func<RemoteConnection, Task<CommandOutcome>> send)
    {
        RemoteConnection? connection = _connection;
        return connection is null ? Task.FromResult(CommandOutcome.Of(CommandResultKind.NotConnected)) : send(connection);
    }

    private async Task ConnectAsync(PairedServer server, bool persist, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await DisposeConnectionAsync().ConfigureAwait(false);
            if (persist)
            {
                await _store.SetAsync(StoreKey, server.Serialize(), ct).ConfigureAwait(false);
            }

            RemoteConnectionOptions options = _optionsFor(server);
            options.DeviceName = _device.Name;
            var connection = new RemoteConnection(server, options);
            connection.StateChanged += state =>
            {
                if (ReferenceEquals(_connection, connection))
                {
                    Publish(state);
                }
            };
            connection.Revoked += () => _ = ForgetAfterRevokeAsync(connection);
            Volatile.Write(ref _server, server);
            _connection = connection;
            Publish(RemoteState.Initial with { Status = ConnectionStatus.Connecting, Role = server.Role, ServerName = server.Name });
            connection.Start();
        }
        finally
        {
            _gate.Release();
        }

        PairingChanged?.Invoke();
    }

    // The server revoked this device: delete the token and the pin. The state keeps saying Revoked so the UI can explain.
    private async Task ForgetAfterRevokeAsync(RemoteConnection connection)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(_connection, connection))
            {
                return;
            }

            await _store.RemoveAsync(StoreKey).ConfigureAwait(false);
            Volatile.Write(ref _server, null);
        }
        finally
        {
            _gate.Release();
        }

        PairingChanged?.Invoke();
    }

    private async Task DisposeConnectionAsync()
    {
        RemoteConnection? old = _connection;
        _connection = null;
        if (old is not null)
        {
            await old.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void Publish(RemoteState state)
    {
        Volatile.Write(ref _state, state);
        StateChanged?.Invoke(state);
    }
}
