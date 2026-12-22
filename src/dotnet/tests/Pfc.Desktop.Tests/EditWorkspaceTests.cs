// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Desktop.Views;
using Pfc.Domain;
using Pfc.Show;

namespace Pfc.Desktop.Tests;

/// <summary>The Edit workspace (work package UX6): the lyrics text, the editor in the main window, the themes.</summary>
public class EditWorkspaceTests
{
    // ------------------------------------------------------------------ pasting a whole song

    /// <summary>Accept: paste a whole song with blank lines and section headings and get the right sections, in every language.</summary>
    [Theory]
    [InlineData("en", "Verse 1", "Chorus", "Verse 2", "Bridge", "Pre-chorus", "Ending")]
    [InlineData("nl", "Couplet 1", "Refrein", "Couplet 2", "Brug", "Pre-refrein", "Slot")]
    [InlineData("de", "Strophe 1", "Refrain", "Strophe 2", "Bridge", "Pre-Chorus", "Schluss")]
    [InlineData("fr", "Couplet 1", "Refrain", "Couplet 2", "Pont", "Pré-refrain", "Final")]
    public void A_pasted_song_with_headings_becomes_the_right_sections(string language, string v1, string chorus, string v2, string bridge, string pre, string ending)
    {
        // The headings are read in every language, whatever the language of the interface is.
        foreach (string ui in new[] { "en", language })
        {
            Loc.SetLanguage(ui);
            try
            {
                string pasted = $"{v1}\r\nfirst invented line\r\nsecond invented line\r\n\r\n{pre}:\r\nlift line\r\n\r\n{chorus}\r\nchorus line one\r\nchorus line two\r\n\r\n\r\n"
                    + $"{v2}\r\nverse two line\r\n\r\n({chorus})\r\n\r\n{bridge.ToUpperInvariant()}\r\nbridge line\r\n\r\n{ending}\r\nlast line\r\n";
                ParsedLyrics parsed = SongLyrics.Parse(pasted);
                Assert.Equal(["V1", "PC", "R", "V2", "B", "E"], parsed.Sections.Select(s => s.Label));
                Assert.Equal(
                    [SectionKind.Verse, SectionKind.PreChorus, SectionKind.Chorus, SectionKind.Verse, SectionKind.Bridge, SectionKind.Ending],
                    parsed.Sections.Select(s => s.Kind));
                Assert.Equal("first invented line\nsecond invented line", parsed.Sections[0].Text);
                Assert.Equal("chorus line one\nchorus line two", parsed.Sections[2].Text);
                Assert.Equal("last line", parsed.Sections[5].Text);
                // The chorus named a second time is a repeat, not a new section: the order of the text is kept.
                Assert.True(parsed.HasRepeats);
                Assert.Equal(["V1", "PC", "R", "V2", "R", "B", "E"], parsed.Order);
            }
            finally
            {
                Loc.SetLanguage("en");
            }
        }
    }

    [Fact]
    public void Text_without_headings_becomes_verses_and_a_repeated_block_is_a_repeat()
    {
        ParsedLyrics parsed = SongLyrics.Parse("one a\none b\n\ntwo a\n\none a\none b\n\n\nthree a\n");
        Assert.Equal(["V1", "V2", "V3"], parsed.Sections.Select(s => s.Label));
        Assert.Equal(["V1", "V2", "V1", "V3"], parsed.Order);
        Assert.Equal(0, parsed.Sections[0].Offset);
        Assert.Equal("one a\none b\n\n".Length, parsed.Sections[1].Offset);
    }

    [Theory]
    [InlineData("Verse 3", SectionKind.Verse, 3, null)]
    [InlineData("vers 2:", SectionKind.Verse, 2, null)]
    [InlineData("4.", SectionKind.Verse, 4, null)]
    [InlineData("V2", SectionKind.Verse, 2, null)]
    [InlineData("[R2]", SectionKind.Chorus, 2, null)]
    [InlineData("[A section name that is longer than forty characters]", SectionKind.Other, null, "A section name that is longer than forty characters")]
    [InlineData("Refrein 2", SectionKind.Chorus, 2, null)]
    [InlineData("(Kehrvers)", SectionKind.Chorus, null, null)]
    [InlineData("Brücke", SectionKind.Bridge, null, null)]
    [InlineData("Outro", SectionKind.Ending, null, null)]
    [InlineData("INTRO", SectionKind.Intro, null, null)]
    [InlineData("[Tag]", SectionKind.Other, null, "Tag")]
    [InlineData("[Other]", SectionKind.Other, null, null)]
    public void Headings_are_recognised(string line, SectionKind kind, int? number, string? custom)
    {
        Assert.True(SongLyrics.TryHeading(line, out SectionKind k, out int? n, out string? c));
        Assert.Equal(kind, k);
        Assert.Equal(number, n);
        Assert.Equal(custom, c);
    }

    [Theory]
    [InlineData("an invented line of a song")]
    [InlineData("(2x)")]
    [InlineData("R")]
    [InlineData("[R]")]
    [InlineData("[2x]")]
    [InlineData("[x2]")]
    [InlineData("[G]")]
    [InlineData("[Am7]")]
    [InlineData("[D/F#]")]
    [InlineData("Chorus of angels")]
    [InlineData("Verse 1 and more")]
    [InlineData("1234")]
    [InlineData("0")]
    public void Ordinary_lines_are_not_headings(string line) => Assert.False(SongLyrics.TryHeading(line, out _, out _, out _));

    [Fact]
    public void Sections_written_as_text_read_back_the_same_in_every_language()
    {
        (SectionKind, int, string?, string)[] sections =
        [
            (SectionKind.Intro, 1, null, "intro line"),
            (SectionKind.Verse, 1, null, "a\nb"),
            (SectionKind.Chorus, 1, null, "c\nd"),
            (SectionKind.Chorus, 2, null, "e"),
            (SectionKind.Verse, 2, null, "a\nb"),
            (SectionKind.PreChorus, 1, null, "f"),
            (SectionKind.Bridge, 1, null, string.Empty),
            (SectionKind.Other, 1, "Tag", "g"),
            (SectionKind.Other, 1, null, "h"),
            (SectionKind.Ending, 1, null, "i"),
        ];
        foreach (UiLanguage language in UiLanguages.All)
        {
            Loc.SetLanguage(language.Code);
            try
            {
                string text = SongLyrics.Format(sections, out IReadOnlyList<int> offsets);
                ParsedLyrics parsed = SongLyrics.Parse(text);
                Assert.False(parsed.HasRepeats, language.Code);
                Assert.Equal(sections.Select(s => (s.Item1, s.Item2, s.Item3, s.Item4)), parsed.Sections.Select(s => (s.Kind, s.Number, s.CustomName, s.Text)));
                Assert.Equal(offsets, parsed.Sections.Select(s => s.Offset));
            }
            finally
            {
                Loc.SetLanguage("en");
            }
        }
    }

    /// <summary>Typing anywhere reads the whole text again: what was stored must come back as it was.</summary>
    [Fact]
    public async Task Typing_in_one_section_leaves_the_other_sections_of_a_stored_song_alone()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        var song = new Song
        {
            Title = "Invented",
            Sections =
            [
                // A second chorus before the first, lyric lines that look like headings, and names that look like another kind.
                new SongSection(SectionKind.Chorus, 2, ["second chorus"]),
                new SongSection(SectionKind.Chorus, 1, ["first chorus", "[2x]", "Refrain", "2", "\\o/ hurray", "(Chorus)"]),
                new SongSection(SectionKind.Verse, 1, ["Fin", "[Tag]", "Ende"]),
                new SongSection(SectionKind.Bridge, 2, []),
                new SongSection(SectionKind.Bridge, 1, []),
                new SongSection(SectionKind.Other, 1, ["a"], "Coda"),
                new SongSection(SectionKind.Other, 1, ["b"], "Other 2"),
                new SongSection(SectionKind.Other, 1, ["c"], "V9"),
                new SongSection(SectionKind.Other, 1, ["d"]),
                new SongSection(SectionKind.Verse, 2, ["last verse"]),
            ],
            Arrangements = [new Arrangement("Short", ["R", "V1", "Coda", "R2"])],
        };
        song = song with { Id = await env.Db.Songs.SaveAsync(song) };
        SongEditorViewModel ed = Editor(env, song);
        string[] labels = [.. ed.Sections.Select(s => s.Label)];
        Assert.Equal(["R2", "R", "V1", "B2", "B", "Coda", "Other 2", "V9", "O", "V2"], labels);

        // One character typed at the end, as a text box would do it.
        ed.LyricsText += "!";
        Assert.Equal(labels, ed.Sections.Select(s => s.Label));
        Assert.Equal("last verse\n!", ed.Sections[^1].Text);
        for (int i = 0; i < song.Sections.Count - 1; i++)
        {
            Assert.Equal(song.Sections[i].Lines, ed.Sections[i].ToSection().Lines);
            Assert.Equal(song.Sections[i].Kind, ed.Sections[i].Kind.Value);
        }

        Assert.False(ed.HasRepeats);
        await ed.SaveCommand.ExecuteAsync(null);
        Assert.True(string.IsNullOrEmpty(ed.Errors), ed.Errors);
        Song stored = (await env.Db.Songs.GetAsync(song.Id))!;
        Assert.Equal(["first chorus", "[2x]", "Refrain", "2", "\\o/ hurray", "(Chorus)"], stored.Sections[1].Lines);
        Assert.Equal("Coda", stored.Sections[5].CustomName);
    }

    [Fact]
    public async Task A_song_is_stored_once_and_what_is_typed_during_the_save_stays_unsaved()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        SongEditorViewModel ed = Editor(env, null);
        ed.Title = "Stored Once";
        ed.LyricsText = "Verse 1\nline\n";

        // Two saves at once (a held Ctrl+S): one song.
        Task first = ed.SaveCommand.ExecuteAsync(null);
        Task second = ed.SaveCommand.ExecuteAsync(null);
        ed.Title = "Stored Once, typed on";
        await Task.WhenAll(first, second);
        Assert.Single(await env.Db.Songs.ListAsync());
        Assert.False(ed.IsNew);
        if ((await env.Db.Songs.GetAsync(ed.SongId))!.Title == "Stored Once")
        {
            // The title typed while the save ran is not stored, so the editor must not call it saved.
            Assert.True(ed.IsDirty);
            Assert.False(ed.WasSaved);
        }

        await ed.SaveCommand.ExecuteAsync(null);
        Assert.False(ed.IsDirty);
        Assert.Equal("Stored Once, typed on", (await env.Db.Songs.ListAsync()).Single().Title);
    }

    [Fact]
    public async Task A_section_can_be_moved_more_than_once_and_keeping_the_order_never_overwrites_an_arrangement()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        SongEditorViewModel ed = Editor(env, (await env.Db.Songs.GetAsync(env.Song1))!);
        ed.SelectedSection = ed.Sections[3];
        ed.MoveSectionUpCommand.Execute(null);
        ed.MoveSectionUpCommand.Execute(null);
        ed.MoveSectionUpCommand.Execute(null);
        Assert.Equal(["B", "V1", "R", "V2"], ed.Sections.Select(s => s.Label));
        Assert.Equal("B", ed.SelectedSection!.Label);
        ed.MoveSectionDownCommand.Execute(null);
        Assert.Equal(["V1", "B", "R", "V2"], ed.Sections.Select(s => s.Label));

        ed.Arrangements.Add(new ArrangementRowViewModel { Name = Loc.Get("Arrangement.DefaultName"), LabelsText = "V1 R" });
        ed.LyricsText += "\nChorus\n";
        Assert.True(ed.HasRepeats);
        ed.KeepOrderAsArrangementCommand.Execute(null);
        Assert.Equal(["Standard", "Service order", "Service order 2"], ed.Arrangements.Select(a => a.Name));
        Assert.Equal("V1 R", ed.Arrangements[1].LabelsText);
        Assert.Equal("V1 B R V2 R", ed.Arrangements[2].LabelsText);
    }

    [Fact]
    public void Offsets_count_the_text_as_it_is_also_with_windows_line_ends()
    {
        string text = "Verse 1\r\na\r\n\r\nChorus\r\nb\r\n";
        ParsedLyrics parsed = SongLyrics.Parse(text);
        Assert.Equal(["a", "b"], parsed.Sections.Select(s => s.Text));
        Assert.Equal(text.IndexOf("Chorus", StringComparison.Ordinal), parsed.Sections[1].Offset);
        Assert.Equal(text.IndexOf('b', StringComparison.Ordinal), parsed.Sections[1].TextOffset);
    }

    // ------------------------------------------------------------------ the editor: text and sections follow each other

    private static SongEditorViewModel Editor(TestEnv env, Song? song) =>
        new(env.Db, song, new ImmediateUiDispatcher(), _ => { }, () => env.Main.Themes.Default, () => env.Prefs.SectionColorOverrides);

    [Fact]
    public async Task Pasting_in_the_editor_gives_sections_slides_and_an_arrangement_and_saves_them()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        SongEditorViewModel ed = Editor(env, null);
        Assert.False(ed.IsDirty);
        Assert.Equal("Verse 1\n", ed.LyricsText);

        ed.Title = "Invented Song";
        ed.LyricsText = "Verse 1\nline one\nline two\n\nChorus\nchorus line\n\nVerse 2\nline three\n\nChorus\n\nBridge\nbridge line\n";
        Assert.True(ed.IsDirty);
        Assert.Equal(["V1", "R", "V2", "B"], ed.Sections.Select(s => s.Label));
        Assert.Equal(["Verse 1", "Chorus", "Verse 2", "Bridge"], ed.Sections.Select(s => s.FullName));
        Assert.Equal(["V1", "R", "V2", "B"], ed.Slides.Select(s => s.Label));
        Assert.Equal("line one\nline two", ed.Slides[0].Text);
        Assert.Equal(["SectionVerse", "SectionChorus", "SectionVerse", "SectionBridge"], ed.Slides.Select(s => s.Paint.Token));

        // The text repeats the chorus: the order can be kept as an arrangement, and the repeat leaves the text.
        Assert.True(ed.HasRepeats);
        ed.KeepOrderAsArrangementCommand.Execute(null);
        Assert.False(ed.HasRepeats);
        Assert.Equal("V1 R V2 R B", ed.Arrangements.Single().LabelsText);
        Assert.Equal("Verse 1\nline one\nline two\n\nChorus\nchorus line\n\nVerse 2\nline three\n\nBridge\nbridge line\n", ed.LyricsText);

        await ed.SaveCommand.ExecuteAsync(null);
        Assert.True(string.IsNullOrEmpty(ed.Errors), ed.Errors);
        Assert.False(ed.IsDirty);
        Song stored = (await env.Db.Songs.GetAsync(ed.SongId))!;
        Assert.Equal(["V1", "R", "V2", "B"], stored.Sections.Select(s => s.Label));
        Assert.Equal(["line one", "line two"], stored.Sections[0].Lines);
        Assert.Equal(["V1", "R", "V2", "R", "B"], stored.ResolveSections().Select(s => s.Label));
    }

    [Fact]
    public async Task The_slides_follow_the_typing_and_the_theme_splits_them()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        Theme def = await env.Db.Themes.GetDefaultAsync();
        await env.Db.Themes.SaveAsync(def with { MaxLinesPerSlide = 2 });
        await env.Main.NotifyThemesChangedAsync();
        SongEditorViewModel ed = Editor(env, null);

        ed.LyricsText = "Verse 1\na\n";
        Assert.Equal(["a"], ed.Slides.Select(s => s.Text));
        ed.LyricsText = "Verse 1\na\nb\nc\n";
        Assert.Equal(["V1", "V1b"], ed.Slides.Select(s => s.Label));
        Assert.All(ed.Slides, s => Assert.Equal("Verse 1", s.Name));
        ed.LyricsText = "Verse 1\na\nb\nc\n\nnew text after a blank line";
        Assert.Equal(["V1", "V2"], ed.Sections.Select(s => s.Label));
        Assert.Equal(3, ed.Slides.Count);

        // The section the caret is in is the selected one, and its slides are marked.
        ed.SelectSectionAt(ed.LyricsText.Length);
        Assert.Same(ed.Sections[1], ed.SelectedSection);
        Assert.Equal([false, false, true], ed.Slides.Select(s => s.IsCurrent));
        ed.SelectSectionAt(3);
        Assert.Same(ed.Sections[0], ed.SelectedSection);

        // Choosing a section in the list asks the text to move its caret there.
        int asked = -1;
        ed.CaretRequested += offset => asked = offset;
        ed.SelectedSection = ed.Sections[1];
        Assert.Equal(ed.LyricsText.IndexOf("new text", StringComparison.Ordinal), asked);
    }

    [Fact]
    public async Task Changing_a_section_in_the_inspector_writes_the_text_again()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        SongEditorViewModel ed = Editor(env, (await env.Db.Songs.GetAsync(env.Song1))!);
        Assert.False(ed.IsDirty);
        Assert.StartsWith("Verse 1\nFirst line of the slide\nsecond invented line\n\nChorus\n", ed.LyricsText, StringComparison.Ordinal);

        ed.SelectedSection = ed.Sections[3];
        ed.SelectedSection.Kind = ed.KindOptions.First(k => k.Value == SectionKind.Ending);
        Assert.EndsWith("Ending\nbridge line one\n", ed.LyricsText, StringComparison.Ordinal);
        Assert.True(ed.IsDirty);
        ed.SelectedSection.Kind = ed.KindOptions.First(k => k.Value == SectionKind.Other);
        ed.SelectedSection.CustomName = "Tag";
        Assert.EndsWith("[Tag]\nbridge line one\n", ed.LyricsText, StringComparison.Ordinal);
        Assert.Equal("SectionOther", ed.SelectedSection.Paint.Token);

        ed.SelectedSection = ed.Sections[1];
        ed.MoveSectionUpCommand.Execute(null);
        Assert.StartsWith("Chorus\nchorus line one\nchorus line two\n\nVerse 1\n", ed.LyricsText, StringComparison.Ordinal);
        Assert.Equal(["R", "V1", "V2", "Tag"], ed.Slides.Select(s => s.Label));

        // The operator's own section colour reaches the editor.
        env.Prefs.SectionColorOverrides = SectionColors.WithOverride(null, SectionColorKind.Chorus, "#112233");
        ed.RefreshSlides();
        Assert.Equal("#112233", ed.Sections[0].Paint.Override);
        Assert.Equal("#112233", ed.Slides[0].Paint.Override);
        Assert.Null(ed.Slides[1].Paint.Override);
    }

    // ------------------------------------------------------------------ the workspace

    [Fact]
    public async Task One_song_has_one_editor_and_unsaved_changes_survive_switching_the_workspace()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        EditWorkspaceViewModel edit = env.Main.EditWorkspace;
        Assert.True(edit.IsAvailable);
        Assert.True(EditWorkspaceViewModel.IsThemeGalleryAvailable);

        await env.Main.OpenSongEditorAsync(env.Song1);
        SongEditorViewModel first = edit.Song!;
        Assert.True(env.Main.IsEditWorkspace);
        first.Title = "Changed but not saved";

        // The same song again (from the library, the slides or Ctrl+E): the same editor, no second one.
        await env.Main.OpenSongEditorAsync(env.Song1);
        Assert.Same(first, edit.Song);
        Assert.Equal(PendingEdit.None, edit.Pending);

        // Other workspaces and the themes do not touch the changes.
        env.Main.SelectWorkspace(WorkspaceKind.Show);
        await env.Main.OpenThemesCommand.ExecuteAsync(null);
        Assert.True(edit.IsThemesMode);
        edit.Themes!.CloseCommand.Execute(null);
        Assert.False(edit.IsThemesMode);
        Assert.True(env.Main.IsEditWorkspace);
        env.Main.SelectWorkspace(WorkspaceKind.Show);
        env.Main.SelectWorkspace(WorkspaceKind.Edit);
        Assert.Same(first, edit.Song);
        Assert.Equal("Changed but not saved", edit.Song!.Title);
        Assert.True(edit.Song.IsDirty);
        Assert.Empty(env.Screens.Shown);
    }

    [Fact]
    public async Task Another_song_while_there_are_unsaved_changes_asks_in_a_bar()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        EditWorkspaceViewModel edit = env.Main.EditWorkspace;
        await env.Main.OpenSongEditorAsync(env.Song1);
        SongEditorViewModel first = edit.Song!;
        first.Title = "Renamed One";

        // Keep editing: nothing happens.
        await env.Main.OpenSongEditorAsync(env.Song2);
        Assert.Equal(PendingEdit.OpenSong, edit.Pending);
        Assert.Same(first, edit.Song);
        edit.KeepEditingCommand.Execute(null);
        Assert.False(edit.HasPending);
        Assert.Same(first, edit.Song);

        // Save: the changes are stored and the other song opens.
        await env.Main.OpenSongEditorAsync(env.Song2);
        await edit.SavePendingCommand.ExecuteAsync(null);
        await env.WaitForUiAsync(() => edit.Song?.SongId == env.Song2);
        Assert.Equal("Renamed One", (await env.Db.Songs.GetAsync(env.Song1))!.Title);
        Assert.False(edit.HasPending);

        // Discard: the changes are dropped and a new song opens.
        edit.Song!.Title = "Not wanted";
        await env.Main.OpenSongEditorAsync(null);
        Assert.Equal(PendingEdit.OpenSong, edit.Pending);
        edit.DiscardPendingCommand.Execute(null);
        await env.WaitForUiAsync(() => edit.Song is { IsNew: true });
        Assert.Equal("Placeholder Song Two", (await env.Db.Songs.GetAsync(env.Song2))!.Title);

        // A song that cannot be saved stays open with its problem shown.
        edit.Song!.LyricsText = "Verse 1\ntext without a title\n";
        edit.CloseSongCommand.Execute(null);
        Assert.Equal(PendingEdit.Close, edit.Pending);
        await edit.SavePendingCommand.ExecuteAsync(null);
        Assert.NotNull(edit.Song);
        Assert.NotEmpty(edit.Song!.Errors);
        Assert.False(edit.HasPending);

        // Close and discard: back to the Show workspace.
        edit.CloseSongCommand.Execute(null);
        edit.DiscardPendingCommand.Execute(null);
        Assert.Null(edit.Song);
        Assert.True(env.Main.IsShowWorkspace);
    }

    [Fact]
    public async Task Opening_the_workspace_starts_with_the_song_of_the_selected_item()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        Assert.True(env.Main.SelectWorkspace(WorkspaceKind.Edit));
        Assert.True(env.Main.EditWorkspace.ShowEmpty);
        env.Main.SelectWorkspace(WorkspaceKind.Show);

        (string song, _, _) = await env.BuildServiceAsync();
        env.Show.Execute(new ItemSelect(song), CommandOrigin.Operator);
        env.Main.Handle(new KeyAction(KeyCommand.WorkspaceEdit));
        await env.WaitForUiAsync(() => env.Main.EditWorkspace.Song?.SongId == env.Song1);

        // Deleting closes the editor and returns to the slides.
        SongEditorViewModel ed = env.Main.EditWorkspace.Song!;
        await ed.DeleteCommand.ExecuteAsync(null);
        await ed.DeleteCommand.ExecuteAsync(null);
        Assert.Null(env.Main.EditWorkspace.Song);
        Assert.True(env.Main.IsShowWorkspace);
    }

    /// <summary>Accept: editing the live song does not change the live slide until the operator goes to a slide again.</summary>
    [Fact]
    public async Task Editing_the_live_song_leaves_the_live_slide_until_the_operator_goes_to_a_slide_again()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        (string song, _, _) = await env.BuildServiceAsync();
        env.Show.Execute(new SlideGoto(song, 0), CommandOrigin.Operator);
        SlideRef live = env.Show.State.Live!;
        Assert.Equal("First line of the slide\nsecond invented line", live.Text);

        await env.Main.OpenSongEditorAsync(env.Song1);
        SongEditorViewModel ed = env.Main.EditWorkspace.Song!;
        ed.LyricsText = ed.LyricsText.Replace("First line of the slide", "A corrected first line", StringComparison.Ordinal);
        // Typing alone changes nothing outside the editor.
        Assert.Equal(live, env.Show.State.Live);
        env.Main.ServicePanel.SelectedRow = env.Main.ServicePanel.Items.First(r => r.ItemId == song);
        Assert.Equal("First line of the slide\nsecond invented line", env.Main.Grid.Tiles[0].Text);

        await ed.SaveCommand.ExecuteAsync(null);
        await env.WaitForUiAsync(() => env.Main.Grid.Tiles[0].Text.StartsWith("A corrected", StringComparison.Ordinal));
        // Saved and compiled into the service: the grid has the new text, the screen still shows what it showed.
        Assert.Equal(live, env.Show.State.Live);
        Assert.Equal("First line of the slide\nsecond invented line", env.Show.State.Live!.Text);

        env.Show.Execute(new SlideGoto(song, 0), CommandOrigin.Operator);
        Assert.Equal("A corrected first line\nsecond invented line", env.Show.State.Live!.Text);
    }

    // ------------------------------------------------------------------ themes

    [Fact]
    public async Task A_click_in_the_gallery_gives_the_theme_to_the_selected_item_and_leaves_the_live_slide()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        ThemeGalleryViewModel gallery = env.Main.EditWorkspace.Gallery;
        Theme def = await env.Db.Themes.GetDefaultAsync();
        long warmId = await env.Db.Themes.SaveAsync(def with { Id = 0, Name = "Warm", BackgroundColor = "#202830" });
        await env.Main.NotifyThemesChangedAsync();

        // Nothing selected: the pictures are there, but there is nothing to give a theme to.
        gallery.Refresh();
        Assert.Equal(["Default", "Warm"], gallery.Tiles.Select(t => t.Name));
        Assert.True(gallery.Tiles[0].IsDefault);
        Assert.False(gallery.HasTarget);
        await gallery.ApplyCommand.ExecuteAsync(gallery.Tiles[1]);

        (string song, string passage, _) = await env.BuildServiceAsync();
        env.Show.Execute(new SlideGoto(song, 0), CommandOrigin.Operator);
        env.Show.Execute(new ItemSelect(passage), CommandOrigin.Operator);
        SlideRef live = env.Show.State.Live!;
        await env.WaitForUiAsync(() => gallery.HasTarget);
        Assert.Contains("John 3:16", gallery.TargetText, StringComparison.Ordinal);
        Assert.Equal([true, false], gallery.Tiles.Select(t => t.IsApplied));

        await gallery.ApplyCommand.ExecuteAsync(gallery.Tiles[1]);
        Assert.Equal(warmId, env.Main.Workspace.Current!.Items.Single(i => i.Id == passage).ThemeId);
        await env.WaitForUiAsync(() => env.Main.Grid.Tiles.Count > 0 && env.Main.Grid.Tiles[0].Theme.Id == warmId);
        Assert.Null(env.Main.Workspace.Current.Items.Single(i => i.Id == song).ThemeId);
        Assert.Equal([false, true], gallery.Tiles.Select(t => t.IsApplied));
        Assert.Equal(live, env.Show.State.Live);
        // It is stored with the service.
        Assert.Equal(warmId, (await env.Db.Services.GetAsync(env.Main.Workspace.Current.Id))!.Items.Single(i => i.Id == passage).ThemeId);

        // The default theme is given as "follow the default".
        await gallery.ApplyCommand.ExecuteAsync(gallery.Tiles[0]);
        Assert.Null(env.Main.Workspace.Current!.Items.Single(i => i.Id == passage).ThemeId);
        Assert.Equal([true, false], gallery.Tiles.Select(t => t.IsApplied));
    }

    [Fact]
    public async Task Edit_themes_opens_the_theme_editor_in_the_workspace_and_a_saved_theme_reaches_the_gallery()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await env.Main.OpenThemesCommand.ExecuteAsync(null);
        EditWorkspaceViewModel edit = env.Main.EditWorkspace;
        Assert.True(env.Main.IsEditWorkspace && edit.IsThemesMode);
        ThemesViewModel themes = edit.Themes!;
        await env.WaitForUiAsync(() => themes.SelectedTheme is not null && themes.PreviewTheme.Id != 0);
        Assert.NotEqual(0, themes.Themes[0].Theme.Id);

        await themes.NewThemeCommand.ExecuteAsync(null);
        await env.WaitForUiAsync(() => env.Main.EditWorkspace.Gallery.Tiles.Count == 2);

        // Opening the themes again keeps the same editor; closing with no song open returns to the slides.
        await env.Main.OpenThemesCommand.ExecuteAsync(null);
        Assert.Same(themes, edit.Themes);
        themes.CloseCommand.Execute(null);
        Assert.True(env.Main.IsShowWorkspace);
        Assert.Empty(env.Screens.Shown);
    }

    [AvaloniaFact]
    public async Task The_edit_themes_button_of_the_popover_opens_the_theme_editor_and_the_mode_buttons_follow()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            Button themes = window.Toolbar.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ThemesButton");
            themes.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Shots.Settle();
            var flyout = (Flyout)Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout(themes)!;
            Assert.True(flyout.IsOpen);
            Button edit = ((Control)flyout.Content!).GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "EditThemesButton");
            Assert.NotNull(edit.Command);
            // A real click: the button raises Click and then runs its command.
            ((Avalonia.Automation.Provider.IInvokeProvider)Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(edit)).Invoke();
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return env.Main.EditWorkspace.IsThemesMode && env.Main.IsEditWorkspace;
            });
            Assert.False(flyout.IsOpen);

            Button songMode = window.EditWorkspace.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SongMode");
            Button themesMode = window.EditWorkspace.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ThemesMode");
            Assert.True(themesMode.Classes.Contains("active") && !songMode.Classes.Contains("active"));
            ((Avalonia.Automation.Provider.IInvokeProvider)Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(songMode)).Invoke();
            Shots.Settle();
            Assert.True(songMode.Classes.Contains("active") && !themesMode.Classes.Contains("active"));
            window.Close();
        }
    }

    // ------------------------------------------------------------------ keys

    /// <summary>Opening the editor takes the focus along: Space and the arrows do not page the live slide, and Ctrl+S saves at once.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Opening_the_workspace_moves_the_focus_into_it(bool withSong)
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            ListBox items = window.GetVisualDescendants().OfType<ListBox>().First(l => l.IsEffectivelyVisible && l.ItemCount > 0);
            Assert.True(items.ContainerFromIndex(0)!.Focus());
            if (withSong)
            {
                await env.Main.OpenSongEditorAsync(env.Song1);
            }
            else
            {
                await env.Main.EditWorkspace.OpenThemesAsync();
            }

            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return window.EditWorkspace.IsKeyboardFocusWithin;
            });

            var live = env.Show.State.Live;
            string? selected = env.Show.State.SelectedItemId;
            void Press(Key key)
            {
                window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = window });
                Shots.Settle();
            }

            foreach (Key key in new[] { Key.Space, Key.Right, Key.PageDown, Key.D2, Key.R })
            {
                Press(key);
                Assert.Equal(live, env.Show.State.Live);
                Assert.Equal(selected, env.Show.State.SelectedItemId);
            }

            Assert.IsNotType<TextBox>(TopLevel.GetTopLevel(window)!.FocusManager!.GetFocusedElement());

            async Task FocusComesBackAsync() => await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return window.EditWorkspace.IsKeyboardFocusWithin;
            });

            // Asked for again while it is open: the focus had gone back to the list.
            Assert.True(items.ContainerFromIndex(0)!.Focus());
            Shots.Settle();
            Assert.False(window.EditWorkspace.IsKeyboardFocusWithin);
            await (withSong ? env.Main.OpenSongEditorAsync(env.Song1) : env.Main.EditWorkspace.OpenThemesAsync());
            await FocusComesBackAsync();

            // From one side of the workspace to the other: the control that had the focus is hidden.
            await env.Main.EditWorkspace.OpenThemesAsync();
            await FocusComesBackAsync();
            env.Main.EditWorkspace.ShowSongsCommand.Execute(null);
            await FocusComesBackAsync();
            Press(Key.Space);
            Assert.Equal(live, env.Show.State.Live);
            window.Close();
        }
    }

    /// <summary>Accept: while typing, letters and arrows never page; F1 to F4 do work.</summary>
    [AvaloniaFact]
    public async Task While_typing_in_the_editor_letters_and_arrows_never_page_and_F1_to_F4_work()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            string song = env.Show.State.SelectedItemId!;
            await env.Main.OpenSongEditorAsync(env.Song1);
            Shots.Settle();
            ShowState before = env.Show.State;
            Assert.Equal(1, before.Live!.Index);

            void Press(Key key, KeyModifiers modifiers = KeyModifiers.None)
            {
                window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = window });
                Shots.Settle();
            }

            Key[] paging = [Key.Right, Key.Left, Key.Space, Key.PageDown, Key.PageUp, Key.Down, Key.Up, Key.R, Key.B, Key.D1, Key.D2, Key.NumPad3];
            Control[] places =
            [
                window.EditWorkspace.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "LyricsBox"),
                window.EditWorkspace.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "TitleBox"),
                // Also the lists, tabs and buttons of the workspace: in the editor the keys belong to the editor.
                window.EditWorkspace.GetVisualDescendants().OfType<ListBox>().Single(t => t.Name == "SectionList").ContainerFromIndex(0)!,
                window.EditWorkspace.GetVisualDescendants().OfType<Button>().Single(t => t.Name == "SaveSongButton"),
            ];
            foreach (Control place in places)
            {
                Assert.True(place.Focus(), place.GetType().Name);
                Shots.Settle();
                foreach (Key key in paging)
                {
                    Press(key);
                    Assert.Equal(before.Live, env.Show.State.Live);
                    Assert.Equal(song, env.Show.State.SelectedItemId);
                }
            }

            // An open drop-down of the editor is a popup of its own: its keys do not page either.
            ComboBox kind = window.EditWorkspace.GetVisualDescendants().OfType<TabControl>().Single(t => t.Name == "Inspector")
                .GetLogicalDescendants().OfType<ComboBox>().Single(c => c.Name == "KindBox");
            window.EditWorkspace.GetVisualDescendants().OfType<TabControl>().Single(t => t.Name == "Inspector").SelectedIndex = 1;
            Shots.Settle();
            kind.Focus();
            kind.IsDropDownOpen = true;
            Shots.Settle();
            object? inPopup = Avalonia.Controls.TopLevel.GetTopLevel(window)!.FocusManager!.GetFocusedElement();
            Assert.NotNull(inPopup);
            foreach (Key key in paging)
            {
                Press(key);
                Assert.Equal(before.Live, env.Show.State.Live);
                Assert.Equal(song, env.Show.State.SelectedItemId);
            }

            kind.IsDropDownOpen = false;
            Shots.Settle();

            // F1 to F4 work from the text field.
            Assert.True(places[0].Focus());
            Press(Key.F1);
            Assert.True(env.Show.State.Blank);
            Press(Key.F1);
            Assert.False(env.Show.State.Blank);
            Press(Key.F2);
            Assert.True(env.Show.State.Logo);
            Press(Key.F2);
            Press(Key.F3);
            Assert.Null(env.Show.State.Live);
            Press(Key.F4);

            // Ctrl+S saves from inside the workspace.
            SongEditorViewModel ed = env.Main.EditWorkspace.Song!;
            ed.Title = "Saved With The Keyboard";
            places[0].RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.S, KeyModifiers = KeyModifiers.Control, Source = places[0] });
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return !ed.IsDirty;
            });
            Assert.Equal("Saved With The Keyboard", (await env.Db.Songs.GetAsync(env.Song1))!.Title);

            // Back in the Show workspace the arrows page again.
            env.Main.SelectWorkspace(WorkspaceKind.Show);
            Shots.Settle();
            window.Slides.Focusable = true;
            window.Slides.Focus();
            env.Show.Execute(new SlideGoto(song, 1), CommandOrigin.Operator);
            Press(Key.Right);
            Assert.Equal(2, env.Show.State.Live!.Index);
            window.Close();
        }
    }
}
