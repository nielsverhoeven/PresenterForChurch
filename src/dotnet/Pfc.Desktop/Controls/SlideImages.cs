// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Pfc.Desktop.Controls;

/// <summary>
/// The pictures of themes for the drawings of slides, scaled down and kept in memory. Files are read in the background, never on
/// the UI thread (G-5): the first drawing goes without the picture and is repeated when it is there.
/// </summary>
internal static class SlideImages
{
    private const int DecodeWidth = 1280;
    private const int Capacity = 32;
    private const int CheckMilliseconds = 3000;

    private static readonly Dictionary<string, Entry> Entries = new(StringComparer.Ordinal);
    private static long _clock;

    private sealed class Entry
    {
        public Bitmap? Bitmap { get; set; }

        public bool Loaded { get; set; }

        public long Used { get; set; }

        /// <summary>When the file was looked at last (<see cref="Environment.TickCount64"/>).</summary>
        public long Checked { get; set; }

        /// <summary>Modification time and size of the file that was read; null = not read.</summary>
        public (DateTime Time, long Size)? Stamp { get; set; }

        public HashSet<Action> Waiting { get; } = [];
    }

    /// <summary>The picture of a file, or null while it is being read or when it cannot be read. UI thread only.</summary>
    /// <param name="path">The file.</param>
    /// <param name="redraw">Called on the UI thread when the picture has arrived.</param>
    public static IImage? Get(string? path, Action redraw)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        if (!Entries.TryGetValue(path, out Entry? entry))
        {
            entry = new Entry { Checked = Environment.TickCount64 };
            Entries[path] = entry;
            _ = LoadAsync(path, entry);
            if (Entries.Count > Capacity)
            {
                Entries.Remove(Entries.Where(e => e.Value.Loaded).OrderBy(e => e.Value.Used).Select(e => e.Key).FirstOrDefault() ?? string.Empty);
            }
        }

        entry.Used = ++_clock;
        if (!entry.Loaded)
        {
            entry.Waiting.Add(redraw);
        }
        else if (Environment.TickCount64 - entry.Checked > CheckMilliseconds)
        {
            // The file may have been replaced, or a drive that was away may be back. The old picture stays until then.
            entry.Checked = Environment.TickCount64;
            entry.Waiting.Add(redraw);
            _ = LoadAsync(path, entry);
        }

        return entry.Bitmap;
    }

    private static async Task LoadAsync(string path, Entry entry)
    {
        (DateTime Time, long Size)? known = entry.Stamp;
        (Bitmap? bitmap, (DateTime Time, long Size)? stamp) = await Task.Run<(Bitmap?, (DateTime, long)?)>(() =>
        {
            try
            {
                var file = new FileInfo(path);
                (DateTime, long)? now = file.Exists ? (file.LastWriteTimeUtc, file.Length) : null;
                if (now is null || now == known)
                {
                    return (null, now);
                }

                using FileStream stream = File.OpenRead(path);
                return (Bitmap.DecodeToWidth(stream, DecodeWidth), now);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
            {
                return (null, null);
            }
        }).ConfigureAwait(false);
        Dispatcher.UIThread.Post(() =>
        {
            entry.Loaded = true;
            if (stamp is not null && stamp == known)
            {
                entry.Waiting.Clear();
                return;
            }

            bool changed = bitmap is not null || entry.Bitmap is not null;
            entry.Bitmap = bitmap;
            entry.Stamp = stamp;
            if (!changed)
            {
                entry.Waiting.Clear();
                return;
            }

            foreach (Action redraw in entry.Waiting)
            {
                redraw();
            }

            entry.Waiting.Clear();
        });
    }
}
