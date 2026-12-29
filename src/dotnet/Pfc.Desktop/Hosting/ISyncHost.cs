// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Desktop.Hosting;

/// <summary>The outcome of the last sync, as the UI shows it.</summary>
/// <param name="At">When it ended.</param>
/// <param name="Received">Items added or changed on this computer.</param>
/// <param name="Removed">Items removed from this computer.</param>
/// <param name="Sent">Items stored on the server.</param>
/// <param name="Conflicts">Items that changed on both sides.</param>
/// <param name="Skipped">Items or parts that were left out.</param>
/// <param name="Error">The first problem, or null.</param>
/// <param name="Details">Which items conflicted (with the name of the copy), were left out or failed; at most about 20 lines.</param>
public sealed record SyncSummary(DateTimeOffset At, int Received, int Removed, int Sent, int Conflicts, int Skipped, string? Error, IReadOnlyList<string>? Details = null);

/// <summary>The connection with a central server.</summary>
public sealed record SyncStatus(
    bool Connected = false,
    bool Syncing = false,
    string? ServerName = null,
    bool CanWrite = false,
    bool SyncOnStart = true,
    bool PushChanges = false,
    SyncSummary? Last = null,
    string? PreferredLanguage = null);

/// <summary>Library sync as the operator UI needs it.</summary>
public interface ISyncHost
{
    /// <summary>False when this host cannot sync at all.</summary>
    bool IsAvailable { get; }

    /// <summary>The current state (memory only).</summary>
    SyncStatus Status { get; }

    /// <summary>Raised (from any thread) when <see cref="Status"/> changed.</summary>
    event Action? Changed;

    /// <summary>Raised (from any thread) after a sync changed songs, themes, Bibles, media or services in the library.</summary>
    event Action? LibraryChanged;

    /// <summary>Raised (from any thread) when a sync changed the stored form of the loaded service (its id).</summary>
    event Action<long>? LoadedServiceChanged;

    /// <summary>Connects with an enrolment code. Throws with a readable message when that fails.</summary>
    Task ConnectAsync(string serverAddress, string enrolmentCode, CancellationToken cancellationToken = default);

    /// <summary>Forgets the server; the library stays.</summary>
    Task DisconnectAsync(CancellationToken cancellationToken = default);

    /// <summary>Syncs now.</summary>
    Task SyncNowAsync(CancellationToken cancellationToken = default);

    /// <summary>Switches "sync when the application starts".</summary>
    Task SetSyncOnStartAsync(bool value, CancellationToken cancellationToken = default);

    /// <summary>Switches "send my changes to the server".</summary>
    Task SetPushChangesAsync(bool value, CancellationToken cancellationToken = default);
}

/// <summary>A host without sync (<c>--no-engine</c>).</summary>
public sealed class NullSyncHost : ISyncHost
{
    /// <summary>The only instance.</summary>
    public static NullSyncHost Instance { get; } = new();

    /// <inheritdoc />
    public bool IsAvailable => false;

    /// <inheritdoc />
    public SyncStatus Status { get; } = new();

    /// <inheritdoc />
    public event Action? Changed
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public event Action? LibraryChanged
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public event Action<long>? LoadedServiceChanged
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public Task ConnectAsync(string serverAddress, string enrolmentCode, CancellationToken cancellationToken = default) =>
        Task.FromException(new InvalidOperationException("Library sync is not available."));

    /// <inheritdoc />
    public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task SyncNowAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task SetSyncOnStartAsync(bool value, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task SetPushChangesAsync(bool value, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
