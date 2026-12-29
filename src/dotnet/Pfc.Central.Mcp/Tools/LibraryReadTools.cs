// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using ModelContextProtocol.Server;
using Pfc.Central.Contracts;
using Pfc.Domain;

namespace Pfc.Central.Mcp.Tools;

/// <summary>Looking in the library.</summary>
internal sealed class LibraryReadTools(CentralApi api, McpSettings settings)
{
    [McpServerTool(Name = "central_get_status", Title = "Library server status", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Which PfC Central server this is, and what the API key in use may do. Use it to check the connection or after a refusal.")]
    public async Task<StatusView> GetStatusAsync(CancellationToken cancellationToken)
    {
        ApiMe me = await api.GetAsync<ApiMe>("/me", cancellationToken);
        return new StatusView
        {
            ServerName = me.ServerName,
            Address = settings.CentralUrl.ToString(),
            Account = me.Email,
            KeyName = me.KeyName,
            KeyExpiresAt = me.KeyExpiresAt,
            CanWriteSongs = me.CanWriteLibrary && !settings.ReadOnly,
            CanWriteServices = me.CanWriteServices && !settings.ReadOnly,
        };
    }

    [McpServerTool(Name = "central_search_songs", Title = "Search songs", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Finds songs by words from the title, the first line, the songbook with number (\"Psalm 23\"), the authors or the CCLI number. The rest of the lyrics is not searched. Without search: the whole list.")]
    public async Task<SongList> SearchSongsAsync(
        [Description("Words to look for; all have to match")] string? search = null,
        [Description("Page, from 1")] int page = 1,
        [Description("Songs per page, 1 to 200")] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        ApiPage<ApiSongSummary> found = await api.GetAsync<ApiPage<ApiSongSummary>>(
            CentralApi.Query("/songs", ("search", search), ("page", page), ("pageSize", pageSize)), cancellationToken);
        return new SongList(found.Total, found.Page, HasMore(found), [.. found.Items.Select(s => new SongRow
        {
            SongId = s.Id,
            Title = s.Title,
            FirstLine = s.FirstLine.Length > 0 ? s.FirstLine : null,
            Songbook = s.Songbook,
            SongbookNumber = s.SongbookNumber,
            CcliNumber = s.CcliNumber,
            Language = s.Language,
        })]);
    }

    [McpServerTool(Name = "central_get_song", Title = "Read a song", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("One song with its lyrics, arrangements and revision.")]
    public async Task<SongView> GetSongAsync([Description("Id from central_search_songs")] Guid songId, CancellationToken cancellationToken) =>
        SongView.From(await api.GetAsync<ApiSong>($"/songs/{songId}", cancellationToken));

    [McpServerTool(Name = "central_list_bibles", Title = "List Bibles", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("The Bible translations in the library, with the translationId that other tools ask for.")]
    public async Task<BibleList> ListBiblesAsync(CancellationToken cancellationToken)
    {
        var bibles = await AllAsync<ApiFileItem<BiblePayload>>("/bibles", cancellationToken);
        return new BibleList([.. bibles.Select(b => new BibleRow
        {
            TranslationId = b.Content.TranslationId, Name = b.Content.Name, Language = b.Content.Language, LicenceNote = b.Content.LicenceNote,
        })]);
    }

    [McpServerTool(Name = "central_read_bible", Title = "Read a Bible passage", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("The verses of a passage in one translation.")]
    public async Task<PassageView> ReadBibleAsync(
        [Description("From central_list_bibles")] string translationId,
        [Description("For example \"John 3:16-21\" or \"Psalm 23\"; Dutch, German and French book names work too")] string reference,
        CancellationToken cancellationToken)
    {
        ApiPassage passage = await api.GetAsync<ApiPassage>(
            CentralApi.Query($"/bibles/{Uri.EscapeDataString(translationId)}/passage", ("reference", reference)), cancellationToken);
        return new PassageView { TranslationId = passage.TranslationId, Reference = passage.Reference, LicenceNote = passage.LicenceNote, Verses = passage.Verses };
    }

    [McpServerTool(Name = "central_list_themes", Title = "List themes", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("The themes (how slides look), for the themeId of a service or an item. Themes are made in the web pages of PfC Central, not here.")]
    public async Task<ThemeList> ListThemesAsync(CancellationToken cancellationToken) =>
        new([.. (await AllAsync<ApiItem<ThemePayload>>("/themes", cancellationToken)).Select(t => new ThemeRow(t.Id, t.Content.Theme.Name))]);

    [McpServerTool(Name = "central_search_media", Title = "Search media", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Finds images, videos and sound by file name or tag, for a media item in a service. Files are uploaded in the web pages of PfC Central, not here.")]
    public async Task<MediaList> SearchMediaAsync(
        [Description("Words to look for; all have to match")] string? search = null,
        [Description("Page, from 1")] int page = 1,
        [Description("Files per page, 1 to 200")] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        ApiPage<ApiFileItem<MediaPayload>> found = await api.GetAsync<ApiPage<ApiFileItem<MediaPayload>>>(
            CentralApi.Query("/media", ("search", search), ("page", page), ("pageSize", pageSize)), cancellationToken);
        return new MediaList(found.Total, found.Page, HasMore(found),
            [.. found.Items.Select(m => new MediaRow(m.Id, m.Content.FileName, m.Content.MediaType, m.Content.Tags))]);
    }

    internal static bool HasMore<T>(ApiPage<T> page) => (long)page.Page * page.PageSize < page.Total;

    private async Task<List<T>> AllAsync<T>(string path, CancellationToken cancellationToken)
    {
        var all = new List<T>();
        for (int number = 1; ; number++)
        {
            ApiPage<T> page = await api.GetAsync<ApiPage<T>>(CentralApi.Query(path, ("page", number), ("pageSize", CentralApi.MaxPageSize)), cancellationToken);
            all.AddRange(page.Items);
            if (page.Items.Count == 0 || !HasMore(page))
            {
                return all;
            }
        }
    }
}
