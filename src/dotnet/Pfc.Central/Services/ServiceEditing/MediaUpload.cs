// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Central.Services;

/// <summary>Name and type of a file uploaded on the service pages; decided by the server from the extension.</summary>
public static class MediaUpload
{
    /// <summary>A file name without folders or characters the library refuses.</summary>
    public static string SafeFileName(string? name)
    {
        string last = (name ?? string.Empty).Split('/', '\\')[^1];
        string safe = new string([.. last.Select(c => c == ':' || char.IsControl(c) ? '_' : c)]).Trim();
        return safe is "" or "." or ".." ? "file" : safe;
    }

    public static (string MediaType, string ContentType) TypeOf(string fileName) => Path.GetExtension(fileName).ToUpperInvariant() switch
    {
        ".PNG" => ("image", "image/png"),
        ".JPG" or ".JPEG" => ("image", "image/jpeg"),
        ".GIF" => ("image", "image/gif"),
        ".BMP" => ("image", "image/bmp"),
        ".WEBP" => ("image", "image/webp"),
        ".MP4" => ("video", "video/mp4"),
        ".WEBM" => ("video", "video/webm"),
        ".MOV" => ("video", "video/quicktime"),
        ".MP3" => ("audio", "audio/mpeg"),
        ".WAV" => ("audio", "audio/wav"),
        _ => ("other", "application/octet-stream"),
    };
}
