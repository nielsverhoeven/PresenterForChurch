// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using Pfc.Central.Contracts;
using Pfc.Central.Editing;
using Pfc.Central.Resources;
using Pfc.Domain;

namespace Pfc.Central.Services;

/// <summary>
/// What the library API checks before it stores something. The web pages cannot make such content because of how their forms
/// work; a program can.
/// </summary>
public sealed class LibraryApiService(LibraryStore store)
{
    private const int All = 10_000;

    /// <summary>
    /// Refuses a song whose labels or arrangements the applications cannot follow, and tidies its lines as the song editor does. What was
    /// already wrong <paramref name="before"/> does not stop another change.
    /// </summary>
    public static SongPayload CheckSong(SongPayload song, SongPayload? before)
    {
        Payloads.Canonicalize(ItemKinds.Song, song, null);
        song = song with { Sections = [.. song.Sections.Select(s => s with { Lines = SongEditModel.TextLines(string.Join('\n', s.Lines)) })] };
        List<string> problems = [.. Problems(song).Except(before is null ? [] : Problems(before))];
        return problems.Count == 0
            ? song
            : throw Invalid($"{string.Join(" ", problems)} The sections of the song: {string.Join(", ", song.Sections.Select(s => s.Label))}.");
    }

    private static IEnumerable<string> Problems(SongPayload song)
    {
        var labels = song.Sections.Select(s => s.Label).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> unknown = song.Arrangements.SelectMany(a => a.SectionLabels.Where(l => !labels.Contains(l))
            .Select(l => $"The arrangement \"{a.Name}\" names the section {l}, which the song does not have."));
        IEnumerable<string> missing = song.DefaultArrangement is { } name && !song.Arrangements.Any(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase))
            ? [$"The default arrangement \"{name}\" is not one of the arrangements."]
            : [];
        return [.. SongEditModel.From(song).Validate(new UiText()), .. unknown, .. missing];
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

    /// <summary>Refuses a theme with a picture, as background or in a block, that does not exist.</summary>
    public async Task<ThemePayload> CheckThemeAsync(ThemePayload theme, ThemePayload? before, CancellationToken cancellationToken = default)
    {
        Payloads.Canonicalize(ItemKinds.Theme, theme, null);
        foreach (Guid picture in Pictures(theme).Except(before is null ? [] : Pictures(before)))
        {
            if (await store.GetAsync(picture, cancellationToken) is not { Kind: ItemKinds.Media, Deleted: false })
            {
                throw Invalid($"The picture {picture} does not exist in the media.");
            }
        }

        return theme;
    }

    private static IEnumerable<Guid> Pictures(ThemePayload theme) =>
        ThemeLayout.AllBlocks(theme.Theme).Select(b => b.MediaId).Append(theme.BackgroundMediaId).OfType<Guid>();

    /// <summary>The names of what uses an item; empty when it can go without leaving a gap.</summary>
    public async Task<IReadOnlyList<string>> UsesOfAsync(LibraryEntry item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var uses = new List<string>();
        if (item.Kind == ItemKinds.Media)
        {
            uses.AddRange((await store.ListAsync(ItemKinds.Theme, pageSize: All, cancellationToken: cancellationToken)).Items
                .Where(t => t.Payload<ThemePayload>() is { } theme && Pictures(theme).Contains(item.Id))
                .Select(t => $"theme \"{t.Name}\""));
        }

        if (item.Kind == ItemKinds.Service)
        {
            return uses;
        }

        string? translation = item.Payload<BiblePayload>()?.TranslationId;
        uses.AddRange((await store.ListAsync(ItemKinds.Service, pageSize: All, cancellationToken: cancellationToken)).Items
            .Select(e => e.Payload<ServicePayload>()).OfType<ServicePayload>()
            .Where(s => s.DefaultThemeId == item.Id || s.Entries.Any(Uses))
            .Select(s => $"service \"{s.Name}\" of {s.Date:yyyy-MM-dd}"));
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
        // An entry that is as it was never stops a change of the rest.
        if (old is not null && JsonElement.DeepEquals(CentralJson.ToElement(entry), CentralJson.ToElement(old)))
        {
            return entry;
        }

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
                return entry.Slides.Count > 0 || !string.IsNullOrWhiteSpace(entry.Title) ? entry : throw Invalid(where + "a text entry needs a title or a slide.");

            default:
                return entry.MediaId is { } media && (references.Media.ContainsKey(media) || media == old?.MediaId)
                    ? entry
                    : throw Invalid(where + "the media file does not exist.");
        }
    }

    private static CentralException Invalid(string message) => new(ErrorCodes.InvalidPayload, message);
}
