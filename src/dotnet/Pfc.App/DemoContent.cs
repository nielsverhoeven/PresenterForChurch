// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.App;

/// <summary>Built-in demo content with invented placeholder text (no real lyrics or Bible text).</summary>
public static class DemoContent
{
    /// <summary>Translation id of the demo Bible.</summary>
    public const string BibleId = "DEMO";

    /// <summary>Name of the demo service.</summary>
    public const string ServiceName = "Demo service";

    /// <summary>The ids that <see cref="SeedAsync"/> created.</summary>
    /// <param name="ServiceId">The demo service.</param>
    /// <param name="SongIds">The demo songs.</param>
    public sealed record SeedResult(long ServiceId, IReadOnlyList<long> SongIds);

    /// <summary>A small Zefania XML file with invented verses (book 1, chapter 1, verses 1-6).</summary>
    public static string DemoBibleXml() => """
        <?xml version="1.0" encoding="UTF-8"?>
        <XMLBIBLE biblename="Demo Bible" type="x-bible">
          <INFORMATION><title>Demo Bible</title><language>ENG</language><rights>Invented placeholder text</rights></INFORMATION>
          <BIBLEBOOK bnumber="1" bname="Genesis">
            <CHAPTER cnumber="1">
              <VERS vnumber="1">Placeholder verse one, written for demonstration only.</VERS>
              <VERS vnumber="2">Placeholder verse two, also invented.</VERS>
              <VERS vnumber="3">Placeholder verse three continues the invented reading.</VERS>
              <VERS vnumber="4">Placeholder verse four has no meaning at all.</VERS>
              <VERS vnumber="5">Placeholder verse five is here to fill a slide.</VERS>
              <VERS vnumber="6">Placeholder verse six closes the demonstration passage.</VERS>
            </CHAPTER>
          </BIBLEBOOK>
        </XMLBIBLE>
        """;

    /// <summary>
    /// Writes two songs, the demo Bible and a service (welcome text, song, reading, song, announcements) into the library
    /// and returns their ids. Intended for scratch libraries.
    /// </summary>
    public static async Task<SeedResult> SeedAsync(LibraryDatabase db, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        long song1 = await db.Songs.SaveAsync(NewSong("Placeholder Song One", "1000001",
            [Section(SectionKind.Verse, 1, "First placeholder line", "Second placeholder line"),
             Section(SectionKind.Chorus, 1, "Chorus placeholder line", "Another chorus line"),
             Section(SectionKind.Verse, 2, "Third placeholder line", "Fourth placeholder line")]), cancellationToken).ConfigureAwait(false);
        long song2 = await db.Songs.SaveAsync(NewSong("Placeholder Song Two", "1000002",
            [Section(SectionKind.Verse, 1, "Lorem placeholder line", "Ipsum placeholder line"),
             Section(SectionKind.Bridge, 1, "Bridge placeholder line", "Bridge placeholder line two")]), cancellationToken).ConfigureAwait(false);

        if (await db.Bibles.GetAsync(BibleId, cancellationToken).ConfigureAwait(false) is null)
        {
            using var xml = new MemoryStream(Encoding.UTF8.GetBytes(DemoBibleXml()));
            await db.Bibles.ImportZefaniaAsync(xml, BibleId, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        var service = new Service
        {
            Name = ServiceName,
            Items =
            [
                new TextSlidesItem("Welcome", ["Welcome to the demo service", "Please silence your phones"]),
                new SongItem(song1),
                new BiblePassageItem(BibleId, new BibleReference(1, 1, 1, 1, 4)),
                new SongItem(song2),
                new TextSlidesItem("Announcements", ["Placeholder announcement one", "Placeholder announcement two"]),
            ],
        };
        long serviceId = await db.Services.SaveAsync(service, cancellationToken).ConfigureAwait(false);
        return new SeedResult(serviceId, [song1, song2]);
    }

    private static Song NewSong(string title, string ccli, IReadOnlyList<SongSection> sections) =>
        new() { Title = title, CcliNumber = ccli, Language = "en", Authors = ["Placeholder Author"], Sections = sections };

    private static SongSection Section(SectionKind kind, int number, params string[] lines) => new(kind, number, lines);
}
