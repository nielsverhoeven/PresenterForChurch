// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Pfc.Central.Contracts;
using Pfc.Domain;

namespace Pfc.Central.Services;

/// <summary>How the service pages name things.</summary>
public static class ServiceText
{
    /// <summary>Kind, title and summary of one entry, for the order of service.</summary>
    public static (string Title, string Summary) Describe(ServiceEntry entry, ServiceReferences references)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(references);
        switch (entry.Kind)
        {
            case ServiceEntryKind.Song:
                if (entry.SongId is not { } songId || !references.Songs.TryGetValue(songId, out SongPayload? song))
                {
                    return ("Missing song", "not in the library any more");
                }

                string order = string.Join(" · ", song.ToSong().ResolveSections(entry.Arrangement).Select(s => s.Label));
                return (SongTitle(song), entry.Arrangement is null ? order : $"{entry.Arrangement}: {order}");

            case ServiceEntryKind.Bible:
                string reference = BibleReference.TryParse(entry.Reference, out BibleReference? r) ? r.Format("en") : entry.Reference ?? "No reference";
                return (reference, string.IsNullOrEmpty(entry.TranslationId) ? "no translation" : "translation " + entry.TranslationId);

            case ServiceEntryKind.Text:
                string title = !string.IsNullOrWhiteSpace(entry.Title) ? entry.Title
                    : (entry.Slides.Count > 0 ? entry.Slides[0].Split('\n')[0] : null) is { Length: > 0 } first ? first : "Text";
                return (title, Plural(entry.Slides.Count, "slide"));

            default:
                if (entry.MediaId is not { } mediaId || !references.Media.TryGetValue(mediaId, out MediaRef? media))
                {
                    return (entry.Title ?? "Missing media", "not in the library any more");
                }

                return (entry.Title ?? media.Payload.FileName, media.Payload.MediaType);
        }
    }

    public static string SongTitle(SongPayload song)
    {
        ArgumentNullException.ThrowIfNull(song);
        string number = song.SongbookNumber is { } n ? $"{song.Songbook} {n.ToString(CultureInfo.InvariantCulture)} · ".TrimStart() : string.Empty;
        return number + song.Title;
    }

    public static string Plural(int count, string noun) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? string.Empty : "s")}");

    public static string Date(DateOnly date) => date.ToString("ddd yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Time(TimeOnly? time) => time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? string.Empty;
}
