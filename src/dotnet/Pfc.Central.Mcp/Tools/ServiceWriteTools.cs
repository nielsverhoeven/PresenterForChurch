// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Pfc.Central.Contracts;

namespace Pfc.Central.Mcp.Tools;

/// <summary>
/// Planning services. A change names one field or one item, so it is applied to the newest version of the service; when someone else
/// saves at that same moment it is applied again to theirs.
/// </summary>
internal sealed class ServiceWriteTools(CentralApi api)
{
    private const int Attempts = 4;

    [McpServerTool(Name = "central_create_service", Title = "Make a service", Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Makes a new service, as a draft. Empty, or with the order of an earlier service (copyFromServiceId). Then fill it with central_add_service_item.")]
    public async Task<ServiceView> CreateServiceAsync(
        [Description("Name, for example \"Morning service\"")] string name,
        [Description("Date, yyyy-MM-dd")] DateOnly date,
        [Description("Start time, HH:mm")] string? startTime = null,
        [Description("Notes for the team")] string? notes = null,
        [Description("Take over the order of this service")] Guid? copyFromServiceId = null,
        CancellationToken cancellationToken = default)
    {
        if (copyFromServiceId is not { } source)
        {
            var service = new ServicePayload { Name = name, Date = date, StartTime = Time(startTime, null), Notes = SongWriteTools.Text(notes) };
            return await ServiceReadTools.ViewAsync(api, await api.PostAsync<ApiItem<ServicePayload>>("/services", service, cancellationToken), cancellationToken);
        }

        // Check first what can be wrong, so that no half-made copy stays behind.
        Time(startTime, null);
        ApiItem<ServicePayload> copy = await api.PostAsync<ApiItem<ServicePayload>>($"/services/{source}/duplicate", new ApiDuplicate(date, name), cancellationToken);
        return startTime is null && notes is null
            ? await ServiceReadTools.ViewAsync(api, copy, cancellationToken)
            : await ChangeAsync(copy.Id, s => s with { StartTime = Time(startTime, s.StartTime), Notes = SongWriteTools.Changed(notes, s.Notes) }, cancellationToken);
    }

    [McpServerTool(Name = "central_update_service", Title = "Change a service", Destructive = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Changes the name, date, time, status, notes, people or theme of a service. What you leave out stays as it is; an empty text clears a field. The items have tools of their own.")]
    public Task<ServiceView> UpdateServiceAsync(
        [Description("Id of the service")] Guid serviceId,
        [Description("Name")] string? name = null,
        [Description("Date, yyyy-MM-dd")] DateOnly? date = null,
        [Description("Start time, HH:mm")] string? startTime = null,
        [Description("draft keeps it on the server; ready sends it to the presentation application at its next sync")] ServiceStatus? status = null,
        [Description("Notes for the team")] string? notes = null,
        [Description("Everybody with a part in the service; replaces the whole list")] IReadOnlyList<ServicePerson>? people = null,
        [Description("Id of the theme for items without their own, from central_list_themes")] string? defaultThemeId = null,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(serviceId, s => s with
        {
            Name = name ?? s.Name,
            Date = date ?? s.Date,
            StartTime = Time(startTime, s.StartTime),
            Status = status ?? s.Status,
            Notes = SongWriteTools.Changed(notes, s.Notes),
            People = people ?? s.People,
            DefaultThemeId = Id(defaultThemeId, s.DefaultThemeId, "defaultThemeId"),
        }, cancellationToken);

    [McpServerTool(Name = "central_add_service_item", Title = "Add to a service", Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Adds one item to the order of a service. song: songId. bible: translationId and reference. text: title and slides. media: mediaId.")]
    public Task<ServiceView> AddServiceItemAsync(
        [Description("Id of the service")] Guid serviceId,
        [Description("song, bible, text or media")] ServiceEntryKind kind,
        [Description("Song, from central_search_songs")] Guid? songId = null,
        [Description("Arrangement of the song; leave out for its default")] string? arrangement = null,
        [Description("Translation, from central_list_bibles")] string? translationId = null,
        [Description("Passage, for example \"John 3:16-21\"")] string? reference = null,
        [Description("Title of text slides, or a title of your own for a media item")] string? title = null,
        [Description("Text slides, one string per slide")] IReadOnlyList<string>? slides = null,
        [Description("File, from central_search_media")] Guid? mediaId = null,
        [Description("Theme for this item only, from central_list_themes")] Guid? themeId = null,
        [Description("Note for the operator")] string? note = null,
        [Description("Place in the order, from 1; leave out to add at the end")] int? position = null,
        CancellationToken cancellationToken = default)
    {
        var entry = new ServiceEntry
        {
            Kind = kind,
            SongId = songId,
            Arrangement = SongWriteTools.Text(arrangement),
            TranslationId = SongWriteTools.Text(translationId),
            Reference = SongWriteTools.Text(reference),
            Title = SongWriteTools.Text(title),
            Slides = slides ?? [],
            MediaId = mediaId,
            ThemeId = themeId,
            Note = SongWriteTools.Text(note),
        };
        CheckFields(entry);
        return ChangeAsync(serviceId, s =>
        {
            List<ServiceEntry> entries = [.. s.Entries];
            entries.Insert(Place(position ?? entries.Count + 1, entries.Count + 1), entry);
            return s with { Entries = entries };
        }, cancellationToken);
    }

    [McpServerTool(Name = "central_update_service_item", Title = "Change an item of a service", Destructive = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Changes one item of a service. What you leave out stays as it is; an empty text clears a field. For another kind of item: remove this one and add a new one.")]
    public Task<ServiceView> UpdateServiceItemAsync(
        [Description("Id of the service")] Guid serviceId,
        [Description("itemId from central_get_service")] string itemId,
        [Description("Another song; its arrangement is then the default unless you give one")] Guid? songId = null,
        [Description("Arrangement of the song")] string? arrangement = null,
        [Description("Translation")] string? translationId = null,
        [Description("Passage")] string? reference = null,
        [Description("Title of text slides or of a media item")] string? title = null,
        [Description("All text slides")] IReadOnlyList<string>? slides = null,
        [Description("Another file")] Guid? mediaId = null,
        [Description("Id of the theme for this item only")] string? themeId = null,
        [Description("Note for the operator")] string? note = null,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(serviceId, s =>
        {
            List<ServiceEntry> entries = [.. s.Entries];
            int index = Find(entries, itemId);
            ServiceEntry e = entries[index];
            CheckFields(new ServiceEntry
            {
                Kind = e.Kind, SongId = songId, Arrangement = arrangement, TranslationId = translationId, Reference = reference, Title = title,
                Slides = slides ?? [], MediaId = mediaId,
            });
            entries[index] = e with
            {
                SongId = songId ?? e.SongId,
                Arrangement = SongWriteTools.Changed(arrangement, songId is null || songId == e.SongId ? e.Arrangement : null),
                TranslationId = SongWriteTools.Changed(translationId, e.TranslationId),
                Reference = SongWriteTools.Changed(reference, e.Reference),
                Title = SongWriteTools.Changed(title, e.Title),
                Slides = slides ?? e.Slides,
                MediaId = mediaId ?? e.MediaId,
                ThemeId = Id(themeId, e.ThemeId, "themeId"),
                Note = SongWriteTools.Changed(note, e.Note),
            };
            return s with { Entries = entries };
        }, cancellationToken);

    [McpServerTool(Name = "central_move_service_item", Title = "Move an item of a service", Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Moves one item to another place in the order.")]
    public Task<ServiceView> MoveServiceItemAsync(
        [Description("Id of the service")] Guid serviceId,
        [Description("itemId from central_get_service")] string itemId,
        [Description("The new place, from 1")] int position,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(serviceId, s =>
        {
            List<ServiceEntry> entries = [.. s.Entries];
            int index = Find(entries, itemId);
            int place = Place(position, entries.Count);
            ServiceEntry entry = entries[index];
            entries.RemoveAt(index);
            entries.Insert(place, entry);
            return s with { Entries = entries };
        }, cancellationToken);

    [McpServerTool(Name = "central_remove_service_item", Title = "Remove an item from a service", Destructive = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Takes one item out of the order. The song, Bible or file itself stays in the library.")]
    public Task<ServiceView> RemoveServiceItemAsync(
        [Description("Id of the service")] Guid serviceId,
        [Description("itemId from central_get_service")] string itemId,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(serviceId, s =>
        {
            List<ServiceEntry> entries = [.. s.Entries];
            entries.RemoveAt(Find(entries, itemId));
            return s with { Entries = entries };
        }, cancellationToken);

    [McpServerTool(Name = "central_delete_service", Title = "Delete a service", Destructive = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Deletes a whole service for everybody. Ask the user first.")]
    public async Task<Deleted> DeleteServiceAsync(
        [Description("Id of the service")] Guid serviceId,
        [Description("The revision from central_get_service")] long revision,
        CancellationToken cancellationToken = default)
    {
        await api.DeleteAsync($"/services/{serviceId}", revision, cancellationToken);
        return new Deleted(true, "The service is deleted.");
    }

    private async Task<ServiceView> ChangeAsync(Guid serviceId, Func<ServicePayload, ServicePayload> change, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            ApiItem<ServicePayload> current = await api.GetAsync<ApiItem<ServicePayload>>($"/services/{serviceId}", cancellationToken);
            try
            {
                ApiItem<ServicePayload> saved = await api.PutAsync<ApiItem<ServicePayload>>(
                    $"/services/{serviceId}", change(current.Content), current.Revision, cancellationToken);
                return await ServiceReadTools.ViewAsync(api, saved, cancellationToken);
            }
            catch (ChangedException) when (attempt < Attempts)
            {
                // Someone saved in between: apply the change to their version.
            }
        }
    }

    private static int Find(List<ServiceEntry> entries, string itemId) =>
        entries.FindIndex(e => string.Equals(e.Id, itemId, StringComparison.Ordinal)) is >= 0 and int index
            ? index
            : throw new McpException("This service has no item with that itemId. Read the service again with central_get_service.");

    private static int Place(int position, int last) =>
        position >= 1 && position <= last ? position - 1 : throw new McpException($"position is 1 to {last} in this service.");

    private static TimeOnly? Time(string? given, TimeOnly? before) => given switch
    {
        null => before,
        "" => null,
        _ when TimeOnly.TryParseExact(given.Trim(), ["HH:mm", "H:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly time) => time,
        _ => throw new McpException("startTime is written as HH:mm, for example 10:00."),
    };

    private static Guid? Id(string? given, Guid? before, string name) => given switch
    {
        null => before,
        "" => null,
        _ => Guid.TryParse(given, out Guid id) ? id : throw new McpException($"{name} is not an id. Take it from central_list_themes."),
    };

    /// <summary>Refuses fields that do nothing for the kind: they mean that the assistant took the wrong kind.</summary>
    private static void CheckFields(ServiceEntry e)
    {
        (string Name, bool Given, ServiceEntryKind[] Kinds)[] fields =
        [
            ("songId", e.SongId is not null, [ServiceEntryKind.Song]),
            ("arrangement", e.Arrangement is not null, [ServiceEntryKind.Song]),
            ("translationId", e.TranslationId is not null, [ServiceEntryKind.Bible]),
            ("reference", e.Reference is not null, [ServiceEntryKind.Bible]),
            ("title", e.Title is not null, [ServiceEntryKind.Text, ServiceEntryKind.Media]),
            ("slides", e.Slides.Count > 0, [ServiceEntryKind.Text]),
            ("mediaId", e.MediaId is not null, [ServiceEntryKind.Media]),
        ];
        string[] wrong = [.. fields.Where(f => f.Given && !f.Kinds.Contains(e.Kind)).Select(f => f.Name)];
        if (wrong.Length > 0)
        {
            throw new McpException($"An item of kind {CentralJson.ToElement(e.Kind).GetString()} has no {string.Join(", ", wrong)}.");
        }
    }
}
