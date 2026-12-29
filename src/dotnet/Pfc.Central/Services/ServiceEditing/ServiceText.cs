// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Pfc.Central.Contracts;
using Pfc.Central.Resources;
using Pfc.Domain;

namespace Pfc.Central.Services;

/// <summary>How the service pages name things.</summary>
public static class ServiceText
{
    /// <summary>Kind, title and summary of one entry, for the order of service.</summary>
    public static (string Title, string Summary) Describe(ServiceEntry entry, ServiceReferences references, UiText text)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(references);
        ArgumentNullException.ThrowIfNull(text);
        switch (entry.Kind)
        {
            case ServiceEntryKind.Song:
                if (entry.SongId is not { } songId || !references.Songs.TryGetValue(songId, out SongPayload? song))
                {
                    return (text["Services.MissingSong"], text["Services.NotInLibrary"]);
                }

                string order = string.Join(" · ", song.ToSong().ResolveSections(entry.Arrangement).Select(s => s.Label));
                return (SongTitle(song), entry.Arrangement is null ? order : $"{entry.Arrangement}: {order}");

            case ServiceEntryKind.Bible:
                string reference = BibleReference.TryParse(entry.Reference, out BibleReference? r) ? r.Format(text.Language) : entry.Reference ?? text["Services.NoReference"];
                return (reference, string.IsNullOrEmpty(entry.TranslationId) ? text["Services.NoTranslation"] : text["Services.InTranslation", entry.TranslationId]);

            case ServiceEntryKind.Text:
                string title = !string.IsNullOrWhiteSpace(entry.Title) ? entry.Title
                    : (entry.Slides.Count > 0 ? entry.Slides[0].Split('\n')[0] : null) is { Length: > 0 } first ? first : text["Services.Kind.Text"];
                return (title, text.Count("Common.Count.Slide", entry.Slides.Count));

            default:
                if (entry.MediaId is not { } mediaId || !references.Media.TryGetValue(mediaId, out MediaRef? media))
                {
                    return (entry.Title ?? text["Services.MissingMedia"], text["Services.NotInLibrary"]);
                }

                return (entry.Title ?? media.Payload.FileName, text["Common.MediaType." + media.Payload.MediaType]);
        }
    }

    public static string SongTitle(SongPayload song)
    {
        ArgumentNullException.ThrowIfNull(song);
        string number = song.SongbookNumber is { } n ? $"{song.Songbook} {n.ToString(CultureInfo.InvariantCulture)} · ".TrimStart() : string.Empty;
        return number + song.Title;
    }

    /// <summary>The reference as people write it in their language; what cannot be read stays as it is.</summary>
    public static string? Reference(string? reference, UiText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return BibleReference.TryParse(reference, out BibleReference? r) ? r.Format(text.Language, false) : reference;
    }

    public static string Date(DateOnly date, UiText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text["Common.Day." + date.DayOfWeek] + date.ToString(" yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static string Time(TimeOnly? time) => time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? string.Empty;
}
