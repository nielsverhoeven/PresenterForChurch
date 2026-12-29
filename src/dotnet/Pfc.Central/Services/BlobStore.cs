// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pfc.Central.Contracts;
using Pfc.Central.Persistence;

namespace Pfc.Central.Services;

/// <summary>A stored file and whether this call added it.</summary>
public sealed record BlobSaveResult(BlobRef Blob, bool Created);

/// <summary>Files addressed by their SHA-256, under <c>&lt;data&gt;/blobs/ab/cd/&lt;hash&gt;</c>.</summary>
public sealed class BlobStore
{
    private readonly IDbContextFactory<CentralDbContext> _contexts;
    private readonly WriteGate _gate;
    private readonly TimeProvider _time;
    private readonly string _root;

    public BlobStore(IDbContextFactory<CentralDbContext> contexts, WriteGate gate, TimeProvider time, IOptions<CentralOptions> options, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);
        _contexts = contexts;
        _gate = gate;
        _time = time;
        _root = Path.Combine(DataPaths.Resolve(options.Value, environment), "blobs");
        MaxBytes = options.Value.MaxBlobBytes;
    }

    /// <summary>The configured size limit of one file.</summary>
    public long MaxBytes { get; }

    /// <summary>
    /// The folder for files on their way into the store, made when it is missing. It is on the data volume (a container can be
    /// read-only elsewhere) and the clean-up of unused files also empties it.
    /// </summary>
    public string CreateTempFolder() => Directory.CreateDirectory(Path.Combine(_root, "tmp")).FullName;

    /// <summary>True for 64 lower-case hexadecimal characters.</summary>
    public static bool IsHash(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitLower);

    /// <summary>
    /// Streams a file to disk while hashing it. Refuses more than <paramref name="maxBytes"/> (<c>too_large</c>) and a hash other
    /// than <paramref name="expectedHash"/> (<c>hash_mismatch</c>). Saving the same content again is not an error.
    /// </summary>
    public async Task<BlobSaveResult> SaveAsync(Stream content, string? expectedHash, string contentType, long maxBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        string temp = Path.Combine(CreateTempFolder(), Guid.NewGuid().ToString("N"));
        try
        {
            long size = 0;
            string hash;
            using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                int read;
                while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    size += read;
                    if (size > maxBytes)
                    {
                        throw new CentralException(ErrorCodes.TooLarge, $"The file is larger than {maxBytes} bytes.");
                    }

                    hasher.AppendData(buffer.AsSpan(0, read));
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }

                // On disk before the rename, so that a power cut cannot leave a file under its hash with half its content.
                file.Flush(flushToDisk: true);
                hash = Convert.ToHexStringLower(hasher.GetHashAndReset());
            }

            if (expectedHash is not null && !string.Equals(expectedHash, hash, StringComparison.Ordinal))
            {
                throw new CentralException(ErrorCodes.HashMismatch, "The content does not have the given hash.");
            }

            using IDisposable held = await _gate.EnterAsync(cancellationToken);

            // From here on without cancelling: a file without its row would never be cleaned up.
            cancellationToken = CancellationToken.None;
            string path = PathOf(hash);
            // A file of another length is damaged: the upload has the right content.
            var stored = new FileInfo(path);
            if (!stored.Exists || stored.Length != size)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Move(temp, path, overwrite: true);
            }

            await using CentralDbContext db = await _contexts.CreateDbContextAsync(cancellationToken);
            BlobRecord? record = await db.Blobs.FindAsync([hash], cancellationToken);
            bool created = record is null;
            if (record is null)
            {
                record = new BlobRecord { Hash = hash, Size = size, ContentType = contentType, CreatedAt = _time.GetUtcNow() };
                db.Blobs.Add(record);
            }
            else
            {
                // Uploaded again: the clean-up of unused files counts from now.
                record.Size = size;
                record.CreatedAt = _time.GetUtcNow();
            }

            await db.SaveChangesAsync(cancellationToken);

            return new BlobSaveResult(new BlobRef(record.Hash, record.Size, record.ContentType), created);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>Size and content type of a stored file, or null.</summary>
    public async Task<BlobRef?> GetAsync(string hash, CancellationToken cancellationToken = default)
    {
        if (!IsHash(hash))
        {
            return null;
        }

        await using CentralDbContext db = await _contexts.CreateDbContextAsync(cancellationToken);
        BlobRecord? record = await db.Blobs.FindAsync([hash], cancellationToken);
        return record is null || !File.Exists(PathOf(hash)) ? null : new BlobRef(record.Hash, record.Size, record.ContentType);
    }

    /// <summary>True when an item that is not deleted uses the file.</summary>
    public async Task<bool> IsInUseAsync(string hash, CancellationToken cancellationToken = default)
    {
        await using CentralDbContext db = await _contexts.CreateDbContextAsync(cancellationToken);
        return await db.Items.AnyAsync(i => i.BlobHash == hash && !i.Deleted, cancellationToken);
    }

    /// <summary>Opens a stored file (seekable). Throws <see cref="FileNotFoundException"/> when it is not there.</summary>
    public FileStream OpenRead(string hash)
    {
        if (!IsHash(hash))
        {
            throw new FileNotFoundException("Not a blob hash.");
        }

        return new FileStream(PathOf(hash), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, useAsync: true);
    }

    /// <summary>Removes a file that no item uses any more.</summary>
    public async Task DeleteIfUnreferencedAsync(string hash, CancellationToken cancellationToken = default)
    {
        if (!IsHash(hash))
        {
            return;
        }

        using IDisposable held = await _gate.EnterAsync(cancellationToken);
        await using CentralDbContext db = await _contexts.CreateDbContextAsync(cancellationToken);
        if (await db.Items.AnyAsync(i => i.BlobHash == hash && !i.Deleted, cancellationToken))
        {
            return;
        }

        await db.Blobs.Where(b => b.Hash == hash).ExecuteDeleteAsync(cancellationToken);
        File.Delete(PathOf(hash));
    }

    /// <summary>Removes files older than <paramref name="age"/> that were uploaded but never used, and left-over temporary files.</summary>
    public async Task DeleteOrphansAsync(TimeSpan age, CancellationToken cancellationToken = default)
    {
        DateTimeOffset before = _time.GetUtcNow() - age;
        List<string> orphans;
        await using (CentralDbContext db = await _contexts.CreateDbContextAsync(cancellationToken))
        {
            orphans = await db.Blobs.Where(b => b.CreatedAt < before && !db.Items.Any(i => i.BlobHash == b.Hash)).Select(b => b.Hash).ToListAsync(cancellationToken);
        }

        foreach (string hash in orphans)
        {
            await DeleteIfUnreferencedAsync(hash, cancellationToken);
        }

        var temp = new DirectoryInfo(Path.Combine(_root, "tmp"));
        if (temp.Exists)
        {
            foreach (FileInfo file in temp.EnumerateFiles().Where(f => f.LastWriteTimeUtc < DateTime.UtcNow - age))
            {
                file.Delete();
            }
        }
    }

    private string PathOf(string hash) => Path.Combine(_root, hash[..2], hash[2..4], hash);
}
