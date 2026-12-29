// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Contracts;
using Pfc.Central.Editing;
using Pfc.Domain;

namespace Pfc.Central.Services;

/// <summary>
/// What the library API checks before it stores something. The web pages cannot make such content because of how their forms
/// work; a program can.
/// </summary>
public sealed class LibraryApiService(LibraryStore store)
{
    private const int All = 10_000;

    /// <summary>Refuses a song whose labels or arrangements the applications cannot follow.</summary>
    public static SongPayload CheckSong(SongPayload song)
    {
        Payloads.Canonicalize(ItemKinds.Song, song, null);
        List<string> problems = [.. SongEditModel.From(song).Validate()];
        var labels = song.Sections.Select(s => s.Label).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (Arrangement arrangement in song.Arrangements)
        {
            string[] unknown = [.. arrangement.SectionLabels.Where(l => !labels.Contains(l)).Distinct(StringComparer.OrdinalIgnoreCase)];
            if (unknown.Length > 0)
            {
                problems.Add($"The arrangement \"{arrangement.Name}\" names sections the song does not have: {string.Join(", ", unknown)}. The song has: {string.Join(", ", labels)}.");
            }
        }

        if (song.DefaultArrangement is { } name && !song.Arrangements.Any(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            problems.Add($"The default arrangement \"{name}\" is not one of the arrangements.");
        }

        return problems.Count == 0 ? song : throw Invalid(string.Join(" ", problems));
    }

    /// <summary>
    /// Refuses entries that point to nothing, and brings references into the form that is stored. With
    /// <paramref name="before"/> an entry that was in the service already may keep pointing to something that is gone since.
    /// </summary>
    public async Task<ServicePayload> CheckServiceAsync(ServicePayload service, ServicePayload? before, CancellationToken cancellationToken = default)
    {
        Payloads.Canonicalize(ItemKinds.Service, service, null);
        if (service.Date == default)
        {
            throw Invalid("Give the date of the service, for example 2027-01-03.");
        }

        if (service.Entries.Any(e => string.IsNullOrWhiteSpace(e.Id)) || service.Entries.DistinctBy(e => e.Id).Count() != service.Entries.Count)
        {
            throw Invalid("Every entry needs an id of its own; leave the id out for a new entry.");
        }

        ServiceReferences references = await ServiceReferences.LoadAsync(store, [service], cancellationToken);
        Dictionary<string, ServiceEntry> old = (before?.Entries ?? []).DistinctBy(e => e.Id).ToDictionary(e => e.Id);
        if (service.DefaultThemeId is { } theme && theme != before?.DefaultThemeId && !references.Themes.ContainsKey(theme))
        {
            throw Invalid("The default theme does not exist.");
        }

        return service with
        {
            Entries = [.. service.Entries.Select((e, i) => CheckEntry(e, old.GetValueOrDefault(e.Id), references, i + 1))],
        };
    }

    /// <summary>Refuses a theme whose background picture does not exist.</summary>
    public async Task<ThemePayload> CheckThemeAsync(ThemePayload theme, ThemePayload? before, CancellationToken cancellationToken = default)
    {
        Payloads.Canonicalize(ItemKinds.Theme, theme, null);
        return theme.BackgroundMediaId is not { } picture || picture == before?.BackgroundMediaId
            || await store.GetAsync(picture, cancellationToken) is { Kind: ItemKinds.Media, Deleted: false }
                ? theme
                : throw Invalid("The background picture does not exist.");
    }

    /// <summary>The names of what uses an item; empty when it can go without leaving a gap.</summary>
    public async Task<IReadOnlyList<string>> UsesOfAsync(LibraryEntry item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var uses = new List<string>();
        if (item.Kind == ItemKinds.Media)
        {
            foreach (LibraryEntry theme in (await store.ListAsync(ItemKinds.Theme, pageSize: All, cancellationToken: cancellationToken)).Items)
            {
                if (theme.Payload<ThemePayload>()?.BackgroundMediaId == item.Id)
                {
                    uses.Add($"theme \"{theme.Name}\"");
                }
            }
        }

        if (item.Kind == ItemKinds.Service)
        {
            return uses;
        }

        string? translation = item.Payload<BiblePayload>()?.TranslationId;
        foreach (LibraryEntry entry in (await store.ListAsync(ItemKinds.Service, pageSize: All, cancellationToken: cancellationToken)).Items)
        {
            if (entry.Payload<ServicePayload>() is { } service && (service.DefaultThemeId == item.Id || service.Entries.Any(Uses)))
            {
                uses.Add($"service \"{service.Name}\" of {service.Date:yyyy-MM-dd}");
            }
        }

        return uses;

        bool Uses(ServiceEntry e) => item.Kind switch
        {
            ItemKinds.Song => e.SongId == item.Id,
            ItemKinds.Media => e.MediaId == item.Id,
            ItemKinds.Theme => e.ThemeId == item.Id,
            ItemKinds.Bible => e.Kind == ServiceEntryKind.Bible && string.Equals(e.TranslationId, translation, StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private static ServiceEntry CheckEntry(ServiceEntry entry, ServiceEntry? old, ServiceReferences references, int number)
    {
        string where = $"Entry {number}: ";
        if (entry.ThemeId is { } theme && theme != old?.ThemeId && !references.Themes.ContainsKey(theme))
        {
            throw Invalid(where + "its theme does not exist.");
        }

        switch (entry.Kind)
        {
            case ServiceEntryKind.Song:
                if (entry.SongId is not { } songId)
                {
                    throw Invalid(where + "a song entry needs a songId.");
                }

                if (!references.Songs.TryGetValue(songId, out SongPayload? song))
                {
                    return songId == old?.SongId ? entry : throw Invalid(where + "the song does not exist.");
                }

                if (entry.Arrangement is { } wanted && wanted != old?.Arrangement
                    && !song.Arrangements.Any(a => string.Equals(a.Name, wanted, StringComparison.OrdinalIgnoreCase)))
                {
                    throw Invalid($"{where}the song has no arrangement \"{wanted}\"."
                        + (song.Arrangements.Count == 0 ? " It has none; leave it out." : $" It has: {string.Join(", ", song.Arrangements.Select(a => a.Name))}."));
                }

                return entry;

            case ServiceEntryKind.Bible:
                if (!BibleReference.TryParse(entry.Reference, out BibleReference? reference))
                {
                    throw Invalid(where + "the reference cannot be read. Use for example \"John 3:16-21\".");
                }

                if (string.IsNullOrWhiteSpace(entry.TranslationId)
                    || (!references.Bibles.ContainsKey(entry.TranslationId) && entry.TranslationId != old?.TranslationId))
                {
                    throw Invalid($"{where}there is no Bible \"{entry.TranslationId}\". There are: {string.Join(", ", references.Bibles.Keys)}.");
                }

                return entry with { Reference = reference.ToString() };

            case ServiceEntryKind.Text:
                return entry.Slides.Count > 0 ? entry : throw Invalid(where + "a text entry needs at least one slide.");

            default:
                return entry.MediaId is { } media && (references.Media.ContainsKey(media) || media == old?.MediaId)
                    ? entry
                    : throw Invalid(where + "the media file does not exist.");
        }
    }

    private static CentralException Invalid(string message) => new(ErrorCodes.InvalidPayload, message);
}
