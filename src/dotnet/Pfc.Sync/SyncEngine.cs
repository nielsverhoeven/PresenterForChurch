// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text.Json;
using Pfc.Central.Contracts;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Sync;

/// <summary>The stored state of the connection to a central server.</summary>
public sealed record SyncConnectionSettings(
    string? ServerUrl,
    string? ServerName,
    bool CanWrite,
    bool SyncOnStart,
    bool PushChanges,
    SyncReport? LastReport,
    DateTimeOffset? LastSyncAt,
    string? PreferredLanguage = null)
{
    /// <summary>True when a server address and a device token are stored.</summary>
    public bool IsConnected => ServerUrl is not null;
}

/// <summary>
/// Synchronises the library with a central server (design/08-central-server.md). All work is asynchronous and off the caller's
/// thread; one run at a time. Nothing here may be called from the cue path (G-5).
/// </summary>
#pragma warning disable CA1001 // a SemaphoreSlim without a wait handle holds nothing to dispose
public sealed partial class SyncEngine
#pragma warning restore CA1001
{
    private readonly LibraryDatabase _db;
    private readonly Func<Uri, string?, ICentralApi> _api;
    private readonly TimeProvider _time;
    private readonly string _appVersion;
    private readonly MediaFolder _media;
    private readonly SemaphoreSlim _exclusive = new(1, 1);
    private readonly object _gate = new();
    private Task<SyncReport>? _running;
    private CancellationTokenSource? _cancel;

    /// <summary>Creates the engine.</summary>
    /// <param name="db">The library.</param>
    /// <param name="api">Creates the calls for a server address and a device token (null before enrolment).</param>
    /// <param name="time">Clock, for tests.</param>
    /// <param name="appVersion">Version of the application, for tests; items an older version could not read are read again.</param>
    public SyncEngine(LibraryDatabase db, Func<Uri, string?, ICentralApi> api, TimeProvider? time = null, string? appVersion = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(api);
        _db = db;
        _api = api;
        _time = time ?? TimeProvider.System;
        _appVersion = appVersion ?? typeof(SyncEngine).Assembly.GetName().Version?.ToString(3) ?? "0";
        _media = new MediaFolder(db.Path);
    }

    /// <summary>The stored connection settings and the last report.</summary>
    public async Task<SyncConnectionSettings> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyDictionary<string, string> all = await _db.Settings.GetAllAsync(cancellationToken).ConfigureAwait(false);
        string? Get(string key) => all.TryGetValue(key, out string? v) && v.Length > 0 ? v : null;
        SyncReport? last = null;
        if (Get(SyncSettingKeys.LastResult) is { } json)
        {
            try
            {
                last = JsonSerializer.Deserialize<SyncReport>(json, CentralJson.Options);
            }
            catch (JsonException)
            {
                // Written by another version: no last result.
            }
        }

        DateTimeOffset? at = DateTimeOffset.TryParse(Get(SyncSettingKeys.LastAt), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset d) ? d : null;
        bool connected = Get(SyncSettingKeys.Token) is not null;
        return new SyncConnectionSettings(
            connected ? Get(SyncSettingKeys.ServerUrl) : null,
            connected ? Get(SyncSettingKeys.ServerName) : null,
            Get(SyncSettingKeys.CanWrite) == "1",
            Get(SyncSettingKeys.OnStart) != "0",
            Get(SyncSettingKeys.Push) == "1",
            last,
            at,
            connected ? Get(SyncSettingKeys.Language) : null);
    }

    /// <summary>Switches "sync when the application starts".</summary>
    public Task SetSyncOnStartAsync(bool value, CancellationToken cancellationToken = default) =>
        _db.Settings.SetAsync(SyncSettingKeys.OnStart, value ? "1" : "0", cancellationToken);

    /// <summary>Switches "send my changes to the server".</summary>
    public Task SetPushAsync(bool value, CancellationToken cancellationToken = default) =>
        _db.Settings.SetAsync(SyncSettingKeys.Push, value ? "1" : "0", cancellationToken);

    /// <summary>Enrols this computer with a server and stores the token. A running sync is stopped first.</summary>
    /// <exception cref="ArgumentException">The address is not allowed (see <see cref="CentralUrl"/>).</exception>
    /// <exception cref="CentralApiException">The server refused the code or cannot be reached.</exception>
    public async Task ConnectAsync(string serverUrl, string enrolmentCode, string deviceName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(enrolmentCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceName);
        if (!CentralUrl.TryNormalize(serverUrl, out Uri? url))
        {
            throw new ArgumentException("The address must start with https:// (http:// only for this computer).", nameof(serverUrl));
        }

        await StopAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnrolResponse r = await Task.Run(() => _api(url, null).EnrolAsync(new EnrolRequest(enrolmentCode.Trim(), deviceName.Trim(), _appVersion), cancellationToken), cancellationToken).ConfigureAwait(false);
            await _db.Sync.TransactionAsync(s =>
            {
                s.SetSetting(SyncSettingKeys.ServerUrl, url.AbsoluteUri.TrimEnd('/'));
                s.SetSetting(SyncSettingKeys.ServerId, r.ServerId);
                s.SetSetting(SyncSettingKeys.ServerName, r.ServerName);
                s.SetSetting(SyncSettingKeys.DeviceId, r.DeviceId);
                s.SetSetting(SyncSettingKeys.Token, r.Token);
                s.SetSetting(SyncSettingKeys.CanWrite, r.CanWrite ? "1" : "0");
                s.SetSetting(SyncSettingKeys.Cursor, "0");
                // Sending changes is chosen again for every server.
                s.SetSetting(SyncSettingKeys.Push, "0");
                s.DeleteSetting(SyncSettingKeys.LastResult);
                s.DeleteSetting(SyncSettingKeys.LastAt);
                // Everything is read again; what changed where is decided by content.
                s.ResetRevisions();
                s.ClearPending();
                return true;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _exclusive.Release();
        }
    }

    /// <summary>Forgets the server and the token. The library and the links stay.</summary>
    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await StopAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _db.Sync.TransactionAsync(s =>
            {
                foreach (string key in (string[])
                    [
                        SyncSettingKeys.ServerUrl, SyncSettingKeys.ServerId, SyncSettingKeys.ServerName, SyncSettingKeys.DeviceId, SyncSettingKeys.Token,
                        SyncSettingKeys.Cursor, SyncSettingKeys.CanWrite, SyncSettingKeys.Push, SyncSettingKeys.LastResult, SyncSettingKeys.LastAt,
                        SyncSettingKeys.Language,
                    ])
                {
                    s.DeleteSetting(key);
                }

                s.ClearPending();
                return true;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _exclusive.Release();
        }
    }

    /// <summary>Cancels a running sync and waits until it stopped. The caller then holds the engine and must release it.</summary>
    private async Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _cancel?.Cancel();
        }

        await _exclusive.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Cancels a running sync and waits until it stopped (before the library is closed).</summary>
    public async Task CancelAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _exclusive.Release();
    }

    /// <summary>
    /// Runs one sync. While a run is going on, further calls return that run (their token then only ends their own waiting).
    /// Problems with the server or the library are in <see cref="SyncReport.Errors"/>; only cancellation throws.
    /// </summary>
    public Task<SyncReport> SyncAsync(IProgress<SyncProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_running is { IsCompleted: false } running)
            {
                return running.WaitAsync(cancellationToken);
            }

            var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _cancel = cancel;
            _running = Task.Run(() => RunAsync(progress, cancel), CancellationToken.None);
            return _running;
        }
    }

    private async Task<SyncReport> RunAsync(IProgress<SyncProgress>? progress, CancellationTokenSource cancel)
    {
        CancellationToken ct = cancel.Token;
        try
        {
            await _exclusive.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var run = new Run(progress, _time.GetUtcNow(), ct);
                try
                {
                    await SyncCoreAsync(run).ConfigureAwait(false);
                }
                catch (CentralApiException ex)
                {
                    run.Errors.Add(ex.Code == ErrorCodes.Unauthorized ? "The server no longer accepts this computer. Disconnect and connect again with a new code." : ex.Message);
                }
#pragma warning disable CA1031 // a run never ends as an unobserved fault: whatever goes wrong is in the report
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
#pragma warning restore CA1031
                {
                    run.Errors.Add(ex is IOException or UnauthorizedAccessException or StorageException or Microsoft.Data.Sqlite.SqliteException or JsonException or FormatException
                        ? ex.Message
                        : "The sync stopped on an unexpected error (is the server's answer complete?): " + ex.Message);
                }

                SyncReport report = run.ToReport(_time.GetUtcNow());
                if (run.Connected)
                {
                    await _db.Sync.TransactionAsync(s =>
                    {
                        s.SetSetting(SyncSettingKeys.LastResult, JsonSerializer.Serialize(report, CentralJson.Options));
                        s.SetSetting(SyncSettingKeys.LastAt, report.FinishedAt.ToString("O", CultureInfo.InvariantCulture));
                        return true;
                    }, ct).ConfigureAwait(false);
                }

                return report;
            }
            finally
            {
                _exclusive.Release();
            }
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_cancel, cancel))
                {
                    _cancel = null;
                }
            }

            cancel.Dispose();
        }
    }

    private async Task SyncCoreAsync(Run run)
    {
        IReadOnlyDictionary<string, string> all = await _db.Settings.GetAllAsync(run.Token).ConfigureAwait(false);
        if (!all.TryGetValue(SyncSettingKeys.Token, out string? token) || !all.TryGetValue(SyncSettingKeys.ServerUrl, out string? address)
            || !CentralUrl.TryNormalize(address, out Uri? url))
        {
            run.Errors.Add("Not connected to a central server.");
            return;
        }

        run.Connected = true;
        await CleanUpFilesAsync(run.Token).ConfigureAwait(false);
        run.Cursor = all.TryGetValue(SyncSettingKeys.Cursor, out string? c) && long.TryParse(c, NumberStyles.None, CultureInfo.InvariantCulture, out long cursor) ? cursor : 0;
        ICentralApi api = _api(url, token);
        ServerInfo info = await api.GetInfoAsync(run.Token).ConfigureAwait(false);
        if (info.Protocol != SyncProtocol.Version)
        {
            run.Errors.Add("The server speaks another version of the sync protocol. Update the application or the server.");
            return;
        }

        run.MaxBlobBytes = info.MaxBlobBytes;
        // A revision counter below what was seen here means the server was restored from a backup: it is read again like another server.
        long seen = Math.Max(run.Cursor, await _db.Sync.TransactionAsync(s => s.HighestRevision(), run.Token).ConfigureAwait(false));
        bool otherServer = !all.TryGetValue(SyncSettingKeys.ServerId, out string? known) || known != info.ServerId || info.LatestRevision < seen;
        bool newVersion = all.TryGetValue(SyncSettingKeys.AppVersion, out string? version) && version != _appVersion;
        if (otherServer || newVersion)
        {
            run.Cursor = 0;
        }

        await _db.Sync.TransactionAsync(s =>
        {
            if (otherServer)
            {
                s.ResetRevisions();
                s.ClearPending();
                s.SetSetting(SyncSettingKeys.ServerId, info.ServerId);
                s.SetSetting(SyncSettingKeys.Cursor, "0");
            }

            if (newVersion)
            {
                s.ClearHeld();
                s.SetSetting(SyncSettingKeys.Cursor, "0");
            }

            s.SetSetting(SyncSettingKeys.AppVersion, _appVersion);

            s.SetSetting(SyncSettingKeys.ServerName, info.ServerName);
            s.SetSetting(SyncSettingKeys.CanWrite, info.CanWrite ? "1" : "0");
            if (UiLanguages.All.Any(l => l.Code == info.Language))
            {
                s.SetSetting(SyncSettingKeys.Language, info.Language!);
            }
            else
            {
                // An older server has no such setting, a newer one can have a language that is not in this version.
                s.DeleteSetting(SyncSettingKeys.Language);
            }

            return true;
        }, run.Token).ConfigureAwait(false);

        await RewriteMovedPathsAsync(run).ConfigureAwait(false);
        await RestoreMissingMediaAsync(api, run).ConfigureAwait(false);
        await PullAsync(api, run).ConfigureAwait(false);
        await ResolveAsync(api, run).ConfigureAwait(false);
        if (info.CanWrite && all.TryGetValue(SyncSettingKeys.Push, out string? push) && push == "1")
        {
            await PushAsync(api, info, run).ConfigureAwait(false);
        }

        run.Completed = true;
    }

    /// <summary>What one run collects.</summary>
    private sealed class Run(IProgress<SyncProgress>? progress, DateTimeOffset started, CancellationToken token)
    {
        private readonly Dictionary<string, SyncCounts> _kinds = [];

        public CancellationToken Token { get; } = token;

        public bool Connected { get; set; }

        public bool Completed { get; set; }

        public long Cursor { get; set; }

        public List<SyncConflict> Conflicts { get; } = [];

        public List<SyncIssue> Skipped { get; } = [];

        public List<string> Errors { get; } = [];

        public HashSet<long> ChangedServices { get; } = [];

        /// <summary>Local items without a link, by content; built when the first unlinked incoming item arrives.</summary>
        public Dictionary<string, Queue<long>>? UnlinkedSongs { get; set; }

        public Dictionary<string, Queue<long>>? UnlinkedThemes { get; set; }

        public long MaxBlobBytes { get; set; }

        /// <summary>Items that already failed in this run.</summary>
        public HashSet<Guid> Failed { get; } = [];

        public void Report(string stage, int done) => progress?.Report(new SyncProgress(stage, done));

        public void Count(string kind, int pulled = 0, int updated = 0, int deleted = 0, int pushed = 0)
        {
            SyncCounts c = _kinds.GetValueOrDefault(kind) ?? new SyncCounts();
            _kinds[kind] = new SyncCounts(c.Pulled + pulled, c.Updated + updated, c.Deleted + deleted, c.Pushed + pushed);
        }

        public void Skip(string kind, string name, string reason) => Skipped.Add(new SyncIssue(kind, name, reason));

        public void Add(Outcome o)
        {
            Count(o.Kind, o.Change == Change.Added ? 1 : 0, o.Change == Change.Updated ? 1 : 0, o.Change == Change.Deleted ? 1 : 0);
            if (o.Copy is { } copy)
            {
                Conflicts.Add(new SyncConflict(o.Kind, copy.Name, copy.CopyName,
                    $"Changed here and on the server. The server version was taken; yours was saved as \"{copy.CopyName}\", " +
                    "which stays on this computer unless you change it."));
            }

            foreach (SyncIssue issue in o.Issues)
            {
                Skipped.Add(issue);
            }

            if (o.ServiceId is { } id)
            {
                ChangedServices.Add(id);
            }

            ChangedServices.UnionWith(o.ServiceIds);
        }

        public SyncReport ToReport(DateTimeOffset finished) => new()
        {
            Kinds = _kinds.Where(k => k.Value != new SyncCounts()).ToDictionary(k => k.Key, k => k.Value),
            Conflicts = Conflicts,
            Skipped = Skipped,
            Errors = Errors,
            Completed = Completed,
            StartedAt = started,
            FinishedAt = finished,
            Cursor = Cursor,
            ChangedServiceIds = ChangedServices.Order().ToList(),
        };
    }

    private enum Change
    {
        None,
        Added,
        Updated,
        Deleted,
    }

    private sealed record LocalCopy(string Name, string CopyName);

    /// <summary>What a committed transaction did.</summary>
    private sealed record Outcome(string Kind, Change Change = Change.None)
    {
        public LocalCopy? Copy { get; init; }

        public List<SyncIssue> Issues { get; init; } = [];

        /// <summary>A service row that changed.</summary>
        public long? ServiceId { get; init; }

        /// <summary>Further service rows that changed.</summary>
        public List<long> ServiceIds { get; init; } = [];
    }
}
