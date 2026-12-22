// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Sync;

/// <summary>What happened to the items of one kind.</summary>
/// <param name="Pulled">New on this computer.</param>
/// <param name="Updated">Changed on this computer.</param>
/// <param name="Deleted">Removed from this computer.</param>
/// <param name="Pushed">Stored on the server from this computer.</param>
public sealed record SyncCounts(int Pulled = 0, int Updated = 0, int Deleted = 0, int Pushed = 0);

/// <summary>An item that changed on both sides: the server version won and the local one was kept as a copy.</summary>
public sealed record SyncConflict(string Kind, string Name, string CopyName, string Message);

/// <summary>Something that was not applied or not sent, and why.</summary>
public sealed record SyncIssue(string Kind, string Name, string Reason);

/// <summary>Where a run is.</summary>
/// <param name="Stage">"pull", "resolve" or "push".</param>
/// <param name="ItemsDone">Items handled in this stage.</param>
public sealed record SyncProgress(string Stage, int ItemsDone);

/// <summary>The outcome of one sync run.</summary>
public sealed record SyncReport
{
    /// <summary>Counts per kind.</summary>
    public IReadOnlyDictionary<string, SyncCounts> Kinds { get; init; } = new Dictionary<string, SyncCounts>();

    /// <summary>Items that changed on both sides.</summary>
    public IReadOnlyList<SyncConflict> Conflicts { get; init; } = [];

    /// <summary>Items or parts of items that were left out.</summary>
    public IReadOnlyList<SyncIssue> Skipped { get; init; } = [];

    /// <summary>Why the run stopped, or problems with single items. Empty after a clean run.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>True when the run reached its end (single items may still be skipped).</summary>
    public bool Completed { get; init; }

    /// <summary>Start of the run.</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>End of the run.</summary>
    public DateTimeOffset FinishedAt { get; init; }

    /// <summary>The change cursor after the run.</summary>
    public long Cursor { get; init; }

    /// <summary>Local ids of services that were added, changed or removed.</summary>
    public IReadOnlyList<long> ChangedServiceIds { get; init; } = [];

    /// <summary>Items that are new on this computer.</summary>
    public int Pulled => Kinds.Values.Sum(k => k.Pulled);

    /// <summary>Items that changed on this computer.</summary>
    public int Updated => Kinds.Values.Sum(k => k.Updated);

    /// <summary>Items removed from this computer.</summary>
    public int Deleted => Kinds.Values.Sum(k => k.Deleted);

    /// <summary>Items stored on the server.</summary>
    public int Pushed => Kinds.Values.Sum(k => k.Pushed);

    /// <summary>The counts of one kind (zeros when nothing happened).</summary>
    public SyncCounts Of(string kind) => Kinds.TryGetValue(kind, out SyncCounts? c) ? c : new SyncCounts();
}
