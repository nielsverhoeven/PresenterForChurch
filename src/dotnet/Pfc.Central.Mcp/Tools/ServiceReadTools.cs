// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol;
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
        await ViewAsync(api, await api.GetAsync<ApiItem<ServicePayload>>($"/services/{serviceId}", cancellationToken), saved: false, cancellationToken);

    /// <summary>
    /// The service with the titles of what it points to and the findings of the server. With <paramref name="saved"/> a change was made
    /// just before, and this never fails.
    /// </summary>
    internal static async Task<ServiceView> ViewAsync(CentralApi api, ApiItem<ServicePayload> item, bool saved, CancellationToken cancellationToken)
    {
        ServicePayload service = item.Content;
        ApiServiceCheck check;
        try
        {
            check = await api.GetAsync<ApiServiceCheck>($"/services/{item.Id}/check", cancellationToken);
        }
        catch (McpException) when (saved)
        {
            // The change is made: an error would have the assistant make it again.
            check = new ApiServiceCheck(
                [new ApiServiceIssue("info", "The change is saved. Titles and findings could not be read just now; use central_get_service later.", null)],
                new Dictionary<string, string>());
        }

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
                Title = check.Titles.GetValueOrDefault(e.Id) ?? e.Title ?? e.Reference ?? string.Empty,
                SongId = e.SongId,
                Arrangement = e.Arrangement,
                TranslationId = e.TranslationId,
                Reference = e.Reference,
                Slides = e.Kind == ServiceEntryKind.Text ? e.Slides : null,
                MediaId = e.MediaId,
                ThemeId = e.ThemeId,
                Note = e.Note,
            })],
            Findings = [.. check.Issues.Select(f => new ServiceFinding { Severity = f.Severity, Message = f.Message, ItemId = f.EntryId })],
            UpdatedAt = item.UpdatedAt,
            UpdatedBy = item.UpdatedBy,
        };
    }

    private static string? Time(TimeOnly? time) => time?.ToString("HH:mm", CultureInfo.InvariantCulture);
}
