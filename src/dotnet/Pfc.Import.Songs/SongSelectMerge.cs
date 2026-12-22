// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;

namespace Pfc.Import;

/// <summary>
/// What happens when a song from a SongSelect download meets a song that the library already has under the same CCLI song
/// number. The rule is the same in the desktop application and on the central server; each stores the result in its own way.
/// </summary>
public static class SongSelectMerge
{
    /// <summary>
    /// The existing song with the text and credits of the download. It keeps its id and origin (so services keep pointing at
    /// it), its songbook and language, and the arrangements that still fit the new sections.
    /// </summary>
    /// <param name="existing">The song in the library.</param>
    /// <param name="imported">The song read from the download.</param>
    public static Song Into(Song existing, Song imported)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(imported);
        var labels = new HashSet<string>(imported.Sections.Select(s => s.Label), StringComparer.OrdinalIgnoreCase);
        Arrangement[] arrangements = [.. existing.Arrangements.Where(a => a.SectionLabels.All(labels.Contains))];
        string? defaultArrangement = arrangements.Any(a => string.Equals(a.Name, existing.DefaultArrangement, StringComparison.OrdinalIgnoreCase))
            ? existing.DefaultArrangement
            : null;
        return imported with
        {
            Id = existing.Id,
            SourceKey = existing.SourceKey ?? imported.SourceKey,
            Songbook = existing.Songbook,
            SongbookNumber = existing.SongbookNumber,
            Language = existing.Language,
            Authors = imported.Authors.Count > 0 ? imported.Authors : existing.Authors,
            Copyright = imported.Copyright ?? existing.Copyright,
            Arrangements = arrangements,
            DefaultArrangement = defaultArrangement,
        };
    }
}
