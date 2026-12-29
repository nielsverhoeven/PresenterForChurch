// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Show;
using Pfc.Storage;

namespace Pfc.Desktop.Hosting;

/// <summary>Stand-alone host: a real library and a real <see cref="ShowController"/>, but no engine and no server.</summary>
public sealed class NullAppHost : IAppHost
{
    /// <summary>Creates the host around an opened library and controller.</summary>
    public NullAppHost(LibraryDatabase library, ShowController show)
    {
        Library = library;
        Show = show;
    }

    /// <inheritdoc />
    public ShowController Show { get; }

    /// <inheritdoc />
    public LibraryDatabase Library { get; }

    /// <inheritdoc />
    public IPreviewSource Preview { get; } = new NullPreviewSource();

    /// <inheritdoc />
    public IOutputHost Outputs { get; } = new NullOutputHost();

    /// <inheritdoc />
    public IRemoteHost Remote { get; } = new NullRemoteHost();

    /// <inheritdoc />
    public ISyncHost Sync => NullSyncHost.Instance;

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Show.Dispose();
        Library.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>A preview source without frames.</summary>
public sealed class NullPreviewSource : IPreviewSource
{
    /// <inheritdoc />
    public bool TryGetSize(PreviewProfile profile, out int width, out int height)
    {
        width = 0;
        height = 0;
        return false;
    }

    /// <inheritdoc />
    public bool TryCopyNewest(PreviewProfile profile, long afterFrameId, Span<byte> destination, out PreviewFrameInfo info)
    {
        info = default;
        return false;
    }
}

/// <summary>An output host without outputs.</summary>
public sealed class NullOutputHost : IOutputHost
{
    /// <inheritdoc />
    public IReadOnlyList<OutputInfo> Outputs => [];

    /// <inheritdoc />
    public NdiSummary Ndi { get; } = new(false, 0, 0, null);

    /// <inheritdoc />
    public event Action? Changed
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public event Action<Pfc.Engine.Client.OutputProfile>? ScreenClosed
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public IReadOnlyList<MonitorInfo> GetMonitors() => [];

    /// <inheritdoc />
    public void RestartEngine()
    {
    }

    /// <inheritdoc />
    public Task ApplyAsync(OutputSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task SwitchAsync(Pfc.Engine.Client.OutputProfile output, OutputKind kind, bool enabled, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>A remote host that never pairs.</summary>
public sealed class NullRemoteHost : IRemoteHost
{
    /// <inheritdoc />
    public IReadOnlyList<ConnectedClient> ConnectedClients => [];

    /// <inheritdoc />
    public event Action? Changed
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public Task<PairingOffer> BeginPairingAsync(RemoteRole role, CancellationToken cancellationToken = default) =>
        Task.FromException<PairingOffer>(new InvalidOperationException("No remote server is running."));

    /// <inheritdoc />
    public Task CancelPairingAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task<IReadOnlyList<RemoteDevice>> GetPairedDevicesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<RemoteDevice>>([]);

    /// <inheritdoc />
    public Task<bool> RevokeAsync(string deviceId, CancellationToken cancellationToken = default) => Task.FromResult(false);
}
