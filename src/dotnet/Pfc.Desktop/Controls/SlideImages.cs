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

    private static readonly Dictionary<string, Entry> Entries = new(StringComparer.Ordinal);
    private static long _clock;

    private sealed class Entry
    {
        public Bitmap? Bitmap { get; set; }

        public bool Loaded { get; set; }

        public long Used { get; set; }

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
            entry = new Entry();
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

        return entry.Bitmap;
    }

    private static async Task LoadAsync(string path, Entry entry)
    {
        Bitmap? bitmap = await Task.Run(() =>
        {
            try
            {
                using FileStream stream = File.OpenRead(path);
                return Bitmap.DecodeToWidth(stream, DecodeWidth);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
            {
                return null;
            }
        }).ConfigureAwait(false);
        Dispatcher.UIThread.Post(() =>
        {
            entry.Bitmap = bitmap;
            entry.Loaded = true;
            foreach (Action redraw in entry.Waiting)
            {
                redraw();
            }

            entry.Waiting.Clear();
        });
    }
}
