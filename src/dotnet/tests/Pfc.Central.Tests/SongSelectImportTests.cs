// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using Pfc.Central.Contracts;
using Pfc.Central.Services;
using Pfc.Domain;
using Pfc.Import;

namespace Pfc.Central.Tests;

/// <summary>Import of SongSelect downloads into the central library; invented placeholder text only.</summary>
public sealed class SongSelectImportTests
{
    private const string LyricsText = """
        Placeholder Song Title

        Verse 1
        first placeholder line
        second placeholder line

        Chorus
        chorus placeholder line

        A. Writer | B. Composer
        CCLI Song # 9999001
        © 2001 Example Publishing
        For use solely with the SongSelect® Terms of Use. All rights reserved. www.ccli.com
        CCLI License # 123456
        """;

    private static Song Parse(string text)
    {
        Assert.True(SongSelectFile.TryParse(text, null, out SongSelectSong? parsed));
        return parsed!.Song;
    }

    [Fact]
    public async Task A_first_import_adds_the_song_and_the_same_download_again_changes_nothing()
    {
        await using var server = new CentralFactory();
        SongSelectImportService importer = server.Get<SongSelectImportService>();

        SongSelectImportOutcome added = await importer.ImportAsync(Parse(LyricsText), "editor");
        SongSelectImportOutcome again = await importer.ImportAsync(Parse(LyricsText), "editor");

        Assert.Equal(SongSelectImportStatus.Added, added.Status);
        Assert.Equal((SongSelectImportStatus.Unchanged, added.Item.Id), (again.Status, again.Item.Id));
        SongPayload stored = added.Item.Payload<SongPayload>()!;
        Assert.Equal(("Placeholder Song Title", "9999001", "2001 Example Publishing"), (stored.Title, stored.CcliNumber, stored.Copyright));
        Assert.Equal(1, (await server.Get<LibraryStore>().CountByKindAsync())[ItemKinds.Song]);
    }

    [Fact]
    public async Task A_song_with_the_same_number_gets_the_new_text_and_keeps_what_was_set_here()
    {
        await using var server = new CentralFactory();
        LibraryStore store = server.Get<LibraryStore>();
        SongSelectImportService importer = server.Get<SongSelectImportService>();
        var existing = new SongPayload
        {
            Title = "Old Placeholder Title",
            CcliNumber = "9999001",
            Songbook = "Example Book",
            SongbookNumber = 12,
            Language = "nl",
            Sections = [new SongSection(SectionKind.Verse, 1, ["old line"]), new SongSection(SectionKind.Chorus, 1, ["old chorus"])],
            Arrangements = [new Arrangement("Short", ["V1", "R"]), new Arrangement("With bridge", ["V1", "B"])],
            DefaultArrangement = "Short",
        };
        Guid id = (await store.UpsertAsync(ItemKinds.Song, null, existing, null, "seed")).Item!.Id;
        // Another song whose songbook number equals the CCLI number must not be taken for it.
        await store.UpsertAsync(ItemKinds.Song, null, CentralFactory.Song("Decoy 9999001") with { Songbook = "Book", SongbookNumber = 9999001 }, null, "seed");

        Assert.Equal(id, (await importer.FindByCcliNumberAsync(" 9999001 "))!.Id);
        SongSelectImportOutcome outcome = await importer.ImportAsync(Parse(LyricsText), "editor");

        Assert.Equal((SongSelectImportStatus.Updated, id, "editor"), (outcome.Status, outcome.Item.Id, outcome.Item.UpdatedBy));
        SongPayload stored = outcome.Item.Payload<SongPayload>()!;
        Assert.Equal(("Placeholder Song Title", "Example Book", 12, "nl"), (stored.Title, stored.Songbook, stored.SongbookNumber, stored.Language));
        Assert.Equal(["first placeholder line", "second placeholder line"], stored.Sections[0].Lines);
        Assert.Equal(["Short"], stored.Arrangements.Select(a => a.Name));
        Assert.Equal(["A. Writer", "B. Composer"], stored.Authors);
    }

    [Fact]
    public async Task A_download_without_a_number_is_always_a_new_song_and_a_deleted_song_does_not_count()
    {
        await using var server = new CentralFactory();
        LibraryStore store = server.Get<LibraryStore>();
        SongSelectImportService importer = server.Get<SongSelectImportService>();
        // The line ending of this file differs per platform: take out the words, not the line.
        string unnumbered = LyricsText.Replace("CCLI Song # 9999001", string.Empty, StringComparison.Ordinal);
        Assert.Null(Parse(unnumbered).CcliNumber);

        SongSelectImportOutcome first = await importer.ImportAsync(Parse(unnumbered), "editor");
        SongSelectImportOutcome second = await importer.ImportAsync(Parse(unnumbered), "editor");
        Assert.NotEqual(first.Item.Id, second.Item.Id);

        SongSelectImportOutcome numbered = await importer.ImportAsync(Parse(LyricsText), "editor");
        await store.DeleteAsync(numbered.Item.Id, "editor");
        Assert.Null(await importer.FindByCcliNumberAsync("9999001"));
        Assert.Equal(SongSelectImportStatus.Added, (await importer.ImportAsync(Parse(LyricsText), "editor")).Status);
    }

    [Fact]
    public async Task The_page_is_for_people_who_may_change_the_library()
    {
        await using var server = new CentralFactory();
        HttpClient browser = server.Browser();
        using (HttpResponseMessage anonymous = await browser.GetAsync("/songs/import"))
        {
            Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        }

        using HttpResponseMessage signIn = await CentralFactory.SignInAsync(browser, CentralFactory.AdminEmail, CentralFactory.AdminPassword);
        string html = await browser.GetStringAsync("/songs/import");
        Assert.Contains(">Import from SongSelect</h1>", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/songs/import\"", await browser.GetStringAsync("/songs"), StringComparison.Ordinal);
    }
}
