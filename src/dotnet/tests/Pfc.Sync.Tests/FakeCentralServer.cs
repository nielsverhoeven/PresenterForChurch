// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Security.Cryptography;
using Pfc.Central.Contracts;
using Pfc.Sync;

namespace Pfc.Sync.Tests;

/// <summary>An in-memory central server with the push rules of the design, and switches to make calls fail.</summary>
internal sealed class FakeCentralServer : ICentralApi
{
    private readonly Dictionary<Guid, SyncItem> _items = [];
    private long _revision;

    public string ServerId { get; set; } = Guid.NewGuid().ToString("D");

    public string ServerName { get; set; } = "Example server";

    public bool CanWrite { get; set; } = true;

    public int PageSize { get; set; } = SyncProtocol.MaxPageSize;

    public Dictionary<string, byte[]> Blobs { get; } = [];

    public IReadOnlyCollection<SyncItem> Items => _items.Values;

    public List<PushItem> Pushed { get; } = [];

    public int Downloads { get; private set; }

    public int ChangeCalls { get; private set; }

    /// <summary>The call for changes with this number (1-based) fails as if the network dropped.</summary>
    public int FailChangesCall { get; set; }

    /// <summary>The next push is stored, but its answer is lost.</summary>
    public bool LosePushAnswer { get; set; }

    /// <summary>Files that answer "not found".</summary>
    public HashSet<string> MissingBlobs { get; } = [];

    /// <summary>Downloading this file fails as if the network dropped.</summary>
    public string? UnreachableBlob { get; set; }

    /// <summary>Makes a push of these names rejected.</summary>
    public HashSet<string> Reject { get; } = [];

    /// <summary>Runs before a push is handled (to change the server in between).</summary>
    public Action? BeforePush { get; set; }

    public SyncItem Get(Guid id) => _items[id];

    public IEnumerable<SyncItem> OfKind(string kind) => _items.Values.Where(i => i.Kind == kind && !i.Deleted);

    public string AddBlob(byte[] content)
    {
        string hash = Convert.ToHexStringLower(SHA256.HashData(content));
        Blobs[hash] = content;
        return hash;
    }

    public Guid Put<T>(string kind, string name, T payload, byte[]? blob = null, Guid? id = null)
    {
        BlobRef? reference = blob is null ? null : new BlobRef(AddBlob(blob), blob.Length, "application/octet-stream");
        Guid g = id ?? Guid.NewGuid();
        _items[g] = new SyncItem(g, kind, ++_revision, false, name, DateTimeOffset.UnixEpoch, CentralJson.ToElement(payload), reference);
        return g;
    }

    public void Delete(Guid id) => _items[id] = _items[id] with { Deleted = true, Payload = null, Blob = null, Revision = ++_revision };

    public Task<EnrolResponse> EnrolAsync(EnrolRequest request, CancellationToken cancellationToken = default) =>
        request.Code == "good-code"
            ? Task.FromResult(new EnrolResponse("device-1", "token-1", ServerId, ServerName, CanWrite))
            : throw new CentralApiException(ErrorCodes.InvalidCode, "Wrong code.", HttpStatusCode.Unauthorized);

    public Task<ServerInfo> GetInfoAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new ServerInfo(ServerId, ServerName, SyncProtocol.Version, _revision, CanWrite, 10_000_000, Language));

    /// <summary>The preferred language of the church; null like a server from before that setting.</summary>
    public string? Language { get; set; }

    public List<string> KindCalls { get; } = [];

    /// <summary>Downloading this file fails as if the disk did.</summary>
    public string? BrokenBlob { get; set; }

    /// <summary>The change list is answered without its items.</summary>
    public bool NoItems { get; set; }

    /// <summary>Restores a backup: the listed items and the revision counter go back.</summary>
    public (Dictionary<Guid, SyncItem> Items, long Revision) Backup() => (new Dictionary<Guid, SyncItem>(_items), _revision);

    public void Restore((Dictionary<Guid, SyncItem> Items, long Revision) backup)
    {
        _items.Clear();
        foreach ((Guid id, SyncItem item) in backup.Items)
        {
            _items[id] = item;
        }

        _revision = backup.Revision;
    }

    /// <summary>Forgets an item without a tombstone.</summary>
    public void Forget(Guid id) => _items.Remove(id);

    public Task<ChangesResponse> GetChangesAsync(long since, int limit, IReadOnlyList<string> kinds, CancellationToken cancellationToken = default)
    {
        KindCalls.Add(string.Join(',', kinds));
        List<SyncItem> all = _items.Values.Where(i => i.Revision > since && kinds.Contains(i.Kind)).OrderBy(i => i.Revision).ToList();
        List<SyncItem> page = all.Take(Math.Min(limit, PageSize)).ToList();
        return Task.FromResult(new ChangesResponse(ServerId, page, page.Count > 0 ? page[^1].Revision : since, all.Count > page.Count, _revision));
    }

    public Task<ChangesResponse> GetChangesAsync(long since, int limit, CancellationToken cancellationToken = default)
    {
        if (NoItems)
        {
            return Task.FromResult(new ChangesResponse(ServerId, null!, since, false, _revision));
        }

        if (++ChangeCalls == FailChangesCall)
        {
            throw new CentralApiException(CentralApiException.Unreachable, "The network dropped.");
        }

        List<SyncItem> all = _items.Values.Where(i => i.Revision > since).OrderBy(i => i.Revision).ToList();
        List<SyncItem> page = all.Take(Math.Min(limit, PageSize)).ToList();
        return Task.FromResult(new ChangesResponse(ServerId, page, page.Count > 0 ? page[^1].Revision : since, all.Count > page.Count, _revision));
    }

    public async Task DownloadBlobAsync(BlobRef blob, string destinationPath, CancellationToken cancellationToken = default)
    {
        if (blob.Hash == UnreachableBlob)
        {
            throw new CentralApiException(CentralApiException.Unreachable, "The network dropped.");
        }

        if (blob.Hash == BrokenBlob)
        {
            throw new IOException("The disk failed.");
        }

        if (MissingBlobs.Contains(blob.Hash) || !Blobs.TryGetValue(blob.Hash, out byte[]? content))
        {
            throw new CentralApiException(ErrorCodes.NotFound, "No such file.", HttpStatusCode.NotFound);
        }

        Downloads++;
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        await File.WriteAllBytesAsync(destinationPath, content, cancellationToken);
    }

    public async Task UploadBlobAsync(string hash, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        if (AddBlob(buffer.ToArray()) != hash)
        {
            throw new CentralApiException(ErrorCodes.HashMismatch, "Wrong hash.", HttpStatusCode.BadRequest);
        }
    }

    public Task<PushResponse> PushAsync(PushRequest request, CancellationToken cancellationToken = default)
    {
        Assert.InRange(request.Items.Count, 1, SyncProtocol.MaxPushItems);
        BeforePush?.Invoke();
        BeforePush = null;
        var results = new List<PushResult>();
        foreach (PushItem push in request.Items)
        {
            Pushed.Add(push);
            results.Add(Handle(push));
        }

        if (LosePushAnswer)
        {
            LosePushAnswer = false;
            throw new CentralApiException(CentralApiException.Unreachable, "The network dropped.");
        }

        return Task.FromResult(new PushResponse(results, _revision));
    }

    private PushResult Handle(PushItem push)
    {
        PushResult Refuse(string code) => new(push.Id, PushStatus.Rejected, 0, code, "Refused: " + code);

        if (push.Delete)
        {
            return Refuse(ErrorCodes.DeleteNotAllowed);
        }

        if (!ItemKinds.IsPushable(push.Kind))
        {
            return Refuse(ErrorCodes.KindNotAllowed);
        }

        string name = push.Payload!.Value.TryGetProperty("title", out var t) ? t.GetString()!
            : push.Payload.Value.TryGetProperty("theme", out var th) ? th.GetProperty("name").GetString()!
            : push.Payload.Value.GetProperty("fileName").GetString()!;
        if (Reject.Contains(name))
        {
            return Refuse(ErrorCodes.InvalidPayload);
        }

        if (push.BlobHash is not null && !Blobs.ContainsKey(push.BlobHash))
        {
            return Refuse(ErrorCodes.BlobMissing);
        }

        if (!_items.ContainsKey(push.Id) && push.BaseRevision > 0)
        {
            return Refuse(ErrorCodes.NotFound);
        }

        if (_items.TryGetValue(push.Id, out SyncItem? current))
        {
            if (!current.Deleted && current.Payload!.Value.GetRawText() == push.Payload.Value.GetRawText() && current.Blob?.Hash == push.BlobHash)
            {
                return new PushResult(push.Id, PushStatus.Unchanged, current.Revision);
            }

            if (current.Revision != push.BaseRevision || current.Deleted)
            {
                return new PushResult(push.Id, PushStatus.Conflict, current.Revision, Current: current);
            }
        }

        BlobRef? blob = push.BlobHash is null ? null : new BlobRef(push.BlobHash, Blobs[push.BlobHash].Length, "application/octet-stream");
        _items[push.Id] = new SyncItem(push.Id, push.Kind, ++_revision, false, name, DateTimeOffset.UnixEpoch, push.Payload, blob);
        return new PushResult(push.Id, PushStatus.Accepted, _revision);
    }
}
