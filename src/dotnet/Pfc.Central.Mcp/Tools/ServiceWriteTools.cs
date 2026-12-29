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
internal sealed class ServiceWriteTools(CentralApi api, ServiceTurns turns)
{
    private const int Attempts = 6;

    [McpServerTool(Name = "central_create_service", Title = "Make a service", Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Makes a new service, as a draft. Empty, or with the items, start time and theme of an earlier service (copyFromServiceId); the people and notes of that service are not taken over. Then fill it with central_add_service_items.")]
    public async Task<ServiceView> CreateServiceAsync(
        [Description("Name, for example \"Morning service\"")] string name,
        [Description("Date, yyyy-MM-dd")] DateOnly date,
        [Description("Start time, HH:mm")] string? startTime = null,
        [Description("Notes for the team")] string? notes = null,
        [Description("Take over the order of this service")] Guid? copyFromServiceId = null,
        CancellationToken cancellationToken = default)
    {
        ApiItem<ServicePayload> service = copyFromServiceId is { } source
            ? await api.PostAsync<ApiItem<ServicePayload>>(
                $"/services/{source}/duplicate", new ApiDuplicate(date, name, Time(startTime, null), notes ?? string.Empty, []), cancellationToken)
            : await api.PostAsync<ApiItem<ServicePayload>>(
                "/services", new ServicePayload { Name = name, Date = date, StartTime = Time(startTime, null), Notes = SongWriteTools.Text(notes) }, cancellationToken);
        return await ServiceReadTools.ViewAsync(api, service, saved: true, cancellationToken);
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

    [McpServerTool(Name = "central_add_service_items", Title = "Add to a service", Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Adds one or more items to the order of a service, in the order given. All of them or, when one does not fit, none.")]
    public Task<ServiceView> AddServiceItemsAsync(
        [Description("Id of the service")] Guid serviceId,
        [Description("The items, in order")] IReadOnlyList<ServiceItemInput> items,
        [Description("Place of the first new item in the order, from 1; leave out to add at the end")] int? position = null,
        CancellationToken cancellationToken = default)
    {
        List<ServiceEntry> added = [.. items.Select(i => new ServiceEntry
        {
            Kind = i.Kind,
            SongId = i.SongId,
            Arrangement = SongWriteTools.Text(i.Arrangement),
            TranslationId = SongWriteTools.Text(i.TranslationId),
            Reference = SongWriteTools.Text(i.Reference),
            Title = SongWriteTools.Text(i.Title),
            Slides = i.Slides ?? [],
            MediaId = i.MediaId,
            ThemeId = i.ThemeId,
            Note = SongWriteTools.Text(i.Note),
        })];
        if (added.Count == 0)
        {
            throw new McpException("Give at least one item.");
        }

        added.ForEach(CheckFields);
        return ChangeAsync(serviceId, s =>
        {
            List<ServiceEntry> entries = [.. s.Entries];
            entries.InsertRange(Place(position ?? entries.Count + 1, entries.Count + 1), added);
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

    private Task<ServiceView> ChangeAsync(Guid serviceId, Func<ServicePayload, ServicePayload> change, CancellationToken cancellationToken) =>
        turns.TakeAsync(serviceId, async () =>
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    ApiItem<ServicePayload> saved = await api.ChangeAsync<ApiItem<ServicePayload>, ServicePayload>($"/services/{serviceId}", change, null, cancellationToken);
                    return await ServiceReadTools.ViewAsync(api, saved, saved: true, cancellationToken);
                }
                catch (ChangedException) when (attempt < Attempts)
                {
                    // Someone else saved in between: apply the change to their version, not at the same moment as another waiting one.
                    await Task.Delay(Random.Shared.Next(20, 100 * attempt), cancellationToken);
                }
                catch (ChangedException)
                {
                    throw new McpException("Others are changing this service at this moment, so nothing was changed. Try again in a moment.");
                }
            }
        }, cancellationToken);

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
