// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol.Server;
using Pfc.Central.Contracts;

namespace Pfc.Central.Mcp.Tools;

/// <summary>Looking at services.</summary>
internal sealed class ServiceReadTools(CentralApi api)
{
    [McpServerTool(Name = "central_list_services", Title = "List services", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Services in order of date, oldest first. Give from and to for a period.")]
    public async Task<ServiceList> ListServicesAsync(
        [Description("Words from the name")] string? search = null,
        [Description("First date, yyyy-MM-dd")] DateOnly? from = null,
        [Description("Last date, yyyy-MM-dd")] DateOnly? to = null,
        [Description("draft or ready; leave out for both")] ServiceStatus? status = null,
        [Description("Page, from 1")] int page = 1,
        [Description("Services per page, 1 to 200")] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        ApiPage<ApiServiceSummary> found = await api.GetAsync<ApiPage<ApiServiceSummary>>(
            CentralApi.Query("/services", ("search", search), ("from", from), ("to", to), ("status", status), ("page", page), ("pageSize", pageSize)), cancellationToken);
        return new ServiceList(found.Total, found.Page, LibraryReadTools.HasMore(found), [.. found.Items.Select(s => new ServiceRow
        {
            ServiceId = s.Id, Name = s.Name, Date = s.Date, StartTime = Time(s.StartTime), Status = s.Status, ItemCount = s.EntryCount,
        })]);
    }

    [McpServerTool(Name = "central_get_service", Title = "Read a service", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("One service: its order with the titles of the songs, who does what, notes, and what is still missing.")]
    public async Task<ServiceView> GetServiceAsync([Description("Id from central_list_services")] Guid serviceId, CancellationToken cancellationToken) =>
        await ViewAsync(api, await api.GetAsync<ApiItem<ServicePayload>>($"/services/{serviceId}", cancellationToken), cancellationToken);

    /// <summary>The service with the titles of what it points to and the findings of the server.</summary>
    internal static async Task<ServiceView> ViewAsync(CentralApi api, ApiItem<ServicePayload> item, CancellationToken cancellationToken)
    {
        ServicePayload service = item.Content;
        var titles = new Dictionary<Guid, string>();
        foreach (Guid id in service.Entries.Where(e => e.Kind == ServiceEntryKind.Song).Select(e => e.SongId).OfType<Guid>().Distinct())
        {
            titles[id] = (await api.FindAsync<ApiSong>($"/songs/{id}", cancellationToken))?.Content.Title ?? "(this song is no longer in the library)";
        }

        foreach (Guid id in service.Entries.Where(e => e.Kind == ServiceEntryKind.Media && string.IsNullOrEmpty(e.Title)).Select(e => e.MediaId).OfType<Guid>().Distinct())
        {
            titles[id] = (await api.FindAsync<ApiFileItem<MediaPayload>>($"/media/{id}", cancellationToken))?.Content.FileName ?? "(this file is no longer in the library)";
        }

        List<ApiServiceIssue> findings = await api.GetAsync<List<ApiServiceIssue>>($"/services/{item.Id}/check", cancellationToken);
        return new ServiceView
        {
            ServiceId = item.Id,
            Revision = item.Revision,
            Name = service.Name,
            Date = service.Date,
            StartTime = Time(service.StartTime),
            Status = service.Status,
            Notes = service.Notes,
            People = service.People,
            DefaultThemeId = service.DefaultThemeId,
            Items = [.. service.Entries.Select((e, i) => new ServiceItemView
            {
                Position = i + 1,
                ItemId = e.Id,
                Kind = e.Kind,
                Title = e.Kind switch
                {
                    ServiceEntryKind.Song => titles.GetValueOrDefault(e.SongId ?? Guid.Empty, "(no song)"),
                    ServiceEntryKind.Bible => $"{e.Reference} ({e.TranslationId})",
                    ServiceEntryKind.Media when string.IsNullOrEmpty(e.Title) => titles.GetValueOrDefault(e.MediaId ?? Guid.Empty, "(no file)"),
                    _ => e.Title ?? string.Empty,
                },
                SongId = e.SongId,
                Arrangement = e.Arrangement,
                TranslationId = e.TranslationId,
                Reference = e.Reference,
                Slides = e.Kind == ServiceEntryKind.Text ? e.Slides : null,
                MediaId = e.MediaId,
                ThemeId = e.ThemeId,
                Note = e.Note,
            })],
            Findings = [.. findings.Select(f => new ServiceFinding { Severity = f.Severity, Message = f.Message, ItemId = f.EntryId })],
            UpdatedAt = item.UpdatedAt,
            UpdatedBy = item.UpdatedBy,
        };
    }

    private static string? Time(TimeOnly? time) => time?.ToString("HH:mm", CultureInfo.InvariantCulture);
}
