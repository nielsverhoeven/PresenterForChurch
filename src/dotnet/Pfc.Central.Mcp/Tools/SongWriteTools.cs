// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using ModelContextProtocol.Server;
using Pfc.Central.Contracts;
using Pfc.Domain;

namespace Pfc.Central.Mcp.Tools;

/// <summary>Adding, changing and deleting songs.</summary>
internal sealed class SongWriteTools(CentralApi api)
{
    [McpServerTool(Name = "central_create_song", Title = "Add a song", Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Adds a song to the library. First check with central_search_songs that it is not there yet, and use only lyrics the user gave you or may use.")]
    public async Task<SongView> CreateSongAsync(
        [Description("Title")] string title,
        [Description("The parts, each once, in singing order; repeats go in an arrangement")] IReadOnlyList<SongSectionView> sections,
        [Description("Writers and composers")] IReadOnlyList<string>? authors = null,
        [Description("Copyright line, without the sign")] string? copyright = null,
        [Description("CCLI song number")] string? ccliNumber = null,
        [Description("Songbook, for example \"Psalm\"")] string? songbook = null,
        [Description("Number in the songbook")] int? songbookNumber = null,
        [Description("Language code, for example nl or en")] string? language = null,
        [Description("Other orders, by section label: V1, V2 (verse), R (chorus), PC, B, I, E; a second one gets a number, R2")] IReadOnlyList<Arrangement>? arrangements = null,
        [Description("Name of the arrangement to use when a service does not choose one")] string? defaultArrangement = null,
        CancellationToken cancellationToken = default)
    {
        var song = new SongPayload
        {
            Title = title,
            Sections = SongView.ToSections(sections),
            Authors = authors ?? [],
            Copyright = Text(copyright),
            CcliNumber = Text(ccliNumber),
            Songbook = Text(songbook),
            SongbookNumber = songbookNumber,
            Language = Text(language),
            Arrangements = arrangements ?? [],
            DefaultArrangement = Text(defaultArrangement),
        };
        return SongView.From(await api.PostAsync<ApiSong>("/songs", song, cancellationToken));
    }

    [McpServerTool(Name = "central_update_song", Title = "Change a song", Destructive = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Changes a song. What you leave out stays as it is; an empty text clears a field. A list you give (sections, authors, arrangements) replaces the whole list, so read the song first.")]
    public async Task<SongView> UpdateSongAsync(
        [Description("Id of the song")] Guid songId,
        [Description("The revision from central_get_song, so that no newer change of someone else is lost")] long revision,
        [Description("Title")] string? title = null,
        [Description("All parts of the song")] IReadOnlyList<SongSectionView>? sections = null,
        [Description("All writers and composers")] IReadOnlyList<string>? authors = null,
        [Description("Copyright line, without the sign")] string? copyright = null,
        [Description("CCLI song number")] string? ccliNumber = null,
        [Description("Songbook")] string? songbook = null,
        [Description("Number in the songbook; 0 clears it")] int? songbookNumber = null,
        [Description("Language code")] string? language = null,
        [Description("All arrangements, by section label")] IReadOnlyList<Arrangement>? arrangements = null,
        [Description("Name of the arrangement to use when a service does not choose one")] string? defaultArrangement = null,
        CancellationToken cancellationToken = default)
    {
        ApiSong current = await api.GetAsync<ApiSong>($"/songs/{songId}", cancellationToken);
        SongPayload song = current.Content;
        song = song with
        {
            Title = title ?? song.Title,
            Sections = sections is null ? song.Sections : SongView.ToSections(sections),
            Authors = authors ?? song.Authors,
            Copyright = Changed(copyright, song.Copyright),
            CcliNumber = Changed(ccliNumber, song.CcliNumber),
            Songbook = Changed(songbook, song.Songbook),
            SongbookNumber = songbookNumber switch { null => song.SongbookNumber, 0 => null, _ => songbookNumber },
            Language = Changed(language, song.Language),
            Arrangements = arrangements ?? song.Arrangements,
            DefaultArrangement = Changed(defaultArrangement, song.DefaultArrangement),
        };
        return SongView.From(await api.PutAsync<ApiSong>($"/songs/{songId}", song, revision, cancellationToken));
    }

    [McpServerTool(Name = "central_delete_song", Title = "Delete a song", Destructive = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Deletes a song for everybody, also from the presentation applications at their next sync. Ask the user first. Refused while a service uses the song.")]
    public async Task<Deleted> DeleteSongAsync(
        [Description("Id of the song")] Guid songId,
        [Description("The revision from central_get_song")] long revision,
        CancellationToken cancellationToken = default)
    {
        await api.DeleteAsync($"/songs/{songId}", revision, cancellationToken);
        return new Deleted(true, "The song is deleted.");
    }

    /// <summary>A text that was given, null when it is empty.</summary>
    internal static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Not given: as it was. Empty: cleared.</summary>
    internal static string? Changed(string? given, string? before) => given is null ? before : Text(given);
}
