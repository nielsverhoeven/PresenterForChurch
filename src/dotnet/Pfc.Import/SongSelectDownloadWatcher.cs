// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Pfc.Import;

/// <summary>A SongSelect download that appeared in the watched folder.</summary>
/// <param name="Path">Full path of the file.</param>
/// <param name="Song">The song read from it.</param>
public sealed record SongSelectDownload(string Path, SongSelectSong Song);

/// <summary>
/// Watches a folder (the browser's download folder) for SongSelect downloads the user makes while the import screen is open.
/// Only files that are new or changed since <see cref="Start"/> and that carry a CCLI song number are reported; nothing is changed or deleted.
/// </summary>
public sealed class SongSelectDownloadWatcher : IDisposable
{
    private readonly ConcurrentDictionary<string, string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _reported = new(StringComparer.OrdinalIgnoreCase); // path -> content hash, under _reportLock
    private readonly CancellationTokenSource _cts = new();
    private FileSystemWatcher? _watcher;
    private readonly object _reportLock = new();
    private bool _disposed;

    /// <summary>Creates a watcher for <paramref name="folder"/>.</summary>
    public SongSelectDownloadWatcher(string folder) => Folder = folder;

    /// <summary>The watched folder.</summary>
    public string Folder { get; }

    /// <summary>True while the folder is being watched.</summary>
    public bool IsWatching => _watcher is not null;

    /// <summary>Raised (on a worker thread) for every new SongSelect download.</summary>
    public event Action<SongSelectDownload>? Found;

    /// <summary>The default download folder of the signed-in user.</summary>
    public static string DefaultFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    /// <summary>Starts watching. Returns false when the folder does not exist or cannot be watched.</summary>
    public bool Start()
    {
        if (_watcher is not null)
        {
            return true;
        }

        if (!Directory.Exists(Folder))
        {
            return false;
        }

        try
        {
            // What is in the folder now is not a new download. (Time stamps cannot tell: a download may keep the server's date.)
            foreach (string existing in Directory.EnumerateFiles(Folder))
            {
                if (SongSelectFile.HasKnownExtension(existing))
                {
                    _seen.TryAdd(existing, Stamp(new FileInfo(existing)));
                }
            }

            var watcher = new FileSystemWatcher(Folder)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            watcher.Created += (_, e) => Consider(e.FullPath);
            watcher.Changed += (_, e) => Consider(e.FullPath);
            watcher.Renamed += (_, e) => Consider(e.FullPath);
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Looks at the folder once for downloads since <see cref="Start"/> (for file systems that send no change events).</summary>
    /// <returns>False when the folder cannot be read.</returns>
    public async Task<bool> ScanAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || !Start())
        {
            return false;
        }

        try
        {
            foreach (string path in Directory.EnumerateFiles(Folder).ToArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                await ConsiderAsync(path, cancellationToken).ConfigureAwait(false);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string Stamp(FileInfo info) => $"{info.Length}:{info.LastWriteTimeUtc.Ticks}";

    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await using (stream.ConfigureAwait(false))
        {
            return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts.Cancel();
        _watcher?.Dispose();
        _watcher = null;
        _cts.Dispose();
    }

    private void Consider(string path)
    {
        CancellationToken ct;
        try
        {
            ct = _cts.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        _ = Task.Run(() => ConsiderAsync(path, ct), CancellationToken.None);
    }

    private async Task ConsiderAsync(string path, CancellationToken ct)
    {
        try
        {
            if (!SongSelectFile.HasKnownExtension(path))
            {
                return;
            }

            // The browser may still be writing: read until the file is there and stable.
            for (int attempt = 0; attempt < 12; attempt++)
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    return;
                }

                string stamp = Stamp(info);
                if (_seen.TryGetValue(path, out string? known) && known == stamp)
                {
                    return;
                }

                try
                {
                    // Hashed before the song is read: when the browser writes in between, the next event sees other content and reports again.
                    string hash = info.Length > 0 ? await HashAsync(path, ct).ConfigureAwait(false) : string.Empty;
                    SongSelectSong? song = info.Length > 0 ? await SongSelectFile.ReadAsync(path, ct).ConfigureAwait(false) : null;
                    if (song is { HasCcliNumber: true })
                    {
                        lock (_reportLock)
                        {
                            if (_seen.TryGetValue(path, out known) && known == stamp)
                            {
                                return;
                            }

                            _seen[path] = stamp;
                            if (_reported.TryGetValue(path, out string? reported) && reported == hash)
                            {
                                // Only the time stamp changed: a browser sets the server's date or marks the file after the download.
                                return;
                            }

                            _reported[path] = hash;
                        }

                        Found?.Invoke(new SongSelectDownload(path, song));
                        return;
                    }

                    if (info.Length > 0)
                    {
                        // Readable and not a SongSelect file: some other download.
                        _seen[path] = stamp;
                        return;
                    }
                }
                catch (IOException)
                {
                    // Locked by the browser; try again.
                }
                catch (UnauthorizedAccessException)
                {
                    // Not ours to read (yet).
                }

                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The screen closed.
        }
        catch (ObjectDisposedException)
        {
            // The screen closed.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            // A file that cannot be read is not a download we can offer.
        }
    }
}
