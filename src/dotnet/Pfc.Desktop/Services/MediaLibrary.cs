// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;

namespace Pfc.Desktop.Services;

/// <summary>
/// The pictures that the operator adds to a service. They are copied to the folder <c>media</c> next to the library, so that a
/// service still has its pictures when the original (a download, a USB stick) is gone.
/// </summary>
public static class MediaLibrary
{
    /// <summary>The pictures the engine can read, as patterns for a file dialog.</summary>
    public static IReadOnlyList<string> PicturePatterns { get; } = ["*.png", "*.jpg", "*.jpeg", "*.webp"];

    /// <summary>True when the name ends as a picture that can be shown.</summary>
    public static bool IsPicture(string path) =>
        PicturePatterns.Any(p => path.EndsWith(p[1..], StringComparison.OrdinalIgnoreCase));

    /// <summary>The folder for the pictures of a library.</summary>
    public static string FolderOf(string libraryPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(libraryPath))!, Pfc.Import.ScheduleImport.DefaultMediaFolder);

    /// <summary>
    /// Copies a picture to the folder and returns where it is now: <c>media/&lt;start of its hash&gt;/&lt;name&gt;</c>, so that the
    /// same picture is kept once and two pictures with one name do not get in each other's way. A file that is in the folder
    /// already stays where it is.
    /// </summary>
    public static async Task<string> KeepAsync(string libraryPath, string source, CancellationToken ct = default)
    {
        string folder = FolderOf(libraryPath);
        source = Path.GetFullPath(source);
        string relative = Path.GetRelativePath(folder, source);
        if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            return source;
        }

        await using var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, useAsync: true);
        string hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(from, ct).ConfigureAwait(false))[..16];
        string target = Path.Combine(folder, hash, Path.GetFileName(source));
        if (File.Exists(target) && new FileInfo(target).Length == from.Length)
        {
            return target;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        // Under another name first: a copy that is cut off must not pass for the picture.
        string part = Path.Combine(Path.GetDirectoryName(target)!, Guid.NewGuid().ToString("N") + ".part");
        try
        {
            from.Position = 0;
            await using (var to = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                await from.CopyToAsync(to, ct).ConfigureAwait(false);
            }

            File.Move(part, target, overwrite: true);
        }
        finally
        {
            File.Delete(part);
        }

        return target;
    }
}
