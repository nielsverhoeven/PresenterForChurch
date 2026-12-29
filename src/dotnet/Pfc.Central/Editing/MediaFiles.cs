// SPDX-License-Identifier: GPL-3.0-only
using System.Text.RegularExpressions;

namespace Pfc.Central.Editing;

/// <summary>Names and types of uploaded files.</summary>
public static partial class MediaFiles
{
    private const int MaxNameLength = 200;

    private static readonly Dictionary<string, string> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".webp"] = "image/webp",
        [".bmp"] = "image/bmp", [".tif"] = "image/tiff", [".tiff"] = "image/tiff", [".svg"] = "image/svg+xml",
        [".mp4"] = "video/mp4", [".m4v"] = "video/mp4", [".webm"] = "video/webm", [".mov"] = "video/quicktime",
        [".avi"] = "video/x-msvideo", [".mkv"] = "video/x-matroska", [".wmv"] = "video/x-ms-wmv",
        [".mp3"] = "audio/mpeg", [".wav"] = "audio/wav", [".ogg"] = "audio/ogg", [".m4a"] = "audio/mp4", [".flac"] = "audio/flac",
    };

    /// <summary>What a browser may show from this server itself; everything else is offered as a download.</summary>
    private static readonly HashSet<string> Inline = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png", "image/jpeg", "image/gif", "image/webp", "image/bmp", "video/mp4", "video/webm", "audio/mpeg", "audio/wav", "audio/ogg",
    };

    public static bool MayShowInline(string? contentType) => contentType is not null && Inline.Contains(contentType);

    public static bool IsShowableImage(string? contentType) =>
        MayShowInline(contentType) && contentType!.StartsWith("image/", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for the pictures that the engine of the application can read; it tells them by the extension.</summary>
    public static bool IsShownByApplication(string fileName) =>
        ByExtension.GetValueOrDefault(Path.GetExtension(fileName)) is "image/png" or "image/jpeg" or "image/webp";

    /// <summary>The content type by extension; else what the browser said, when it looks like one.</summary>
    public static string ContentType(string fileName, string? reported)
    {
        if (ByExtension.TryGetValue(Path.GetExtension(fileName), out string? known))
        {
            return known;
        }

        return reported is { Length: <= 100 } && TypeRegex().IsMatch(reported) ? reported.ToLowerInvariant() : "application/octet-stream";
    }

    /// <summary><c>image</c>, <c>video</c>, <c>audio</c> or <c>other</c>. SVG is not a picture the application can show.</summary>
    public static string MediaType(string contentType) => contentType switch
    {
        "image/svg+xml" => "other",
        _ when contentType.StartsWith("image/", StringComparison.Ordinal) => "image",
        _ when contentType.StartsWith("video/", StringComparison.Ordinal) => "video",
        _ when contentType.StartsWith("audio/", StringComparison.Ordinal) => "audio",
        _ => "other",
    };

    /// <summary>A file name without folders and characters that a system refuses; <paramref name="extension"/> is kept or added.</summary>
    public static string SafeName(string? name, string? extension = null)
    {
        string text = name ?? string.Empty;
        text = text[(text.LastIndexOfAny(['/', '\\']) + 1)..];
        text = new string([.. text.Where(c => !char.IsControl(c) && c is not (':' or '*' or '?' or '"' or '<' or '>' or '|'))]).Trim().TrimEnd('.');
        if (text.Length == 0)
        {
            text = "file";
        }

        if (!string.IsNullOrEmpty(extension) && !text.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            text += extension;
        }

        if (text.Length > MaxNameLength)
        {
            string end = Path.GetExtension(text);
            end = end.Length <= 20 ? end : string.Empty;
            text = text[..(MaxNameLength - end.Length)] + end;
        }

        return text;
    }

    public static IReadOnlyList<string> Tags(string? text) =>
        [.. (text ?? string.Empty).Split([',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    [GeneratedRegex(@"\A[A-Za-z0-9.+\-]+/[A-Za-z0-9.+\-]+\z")]
    private static partial Regex TypeRegex();
}
