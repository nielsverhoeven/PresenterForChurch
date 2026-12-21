// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Domain;
using Pfc.Show;
using Pfc.Storage;

namespace Pfc.Desktop.Tests;

/// <summary>The Bible workspace (work package UX7): looking up, clicking, stepping, and getting the passage into the service.</summary>
public class BibleWorkspaceTests
{
    /// <summary>An environment with the demo translation chosen in the Bible workspace.</summary>
    private static async Task<(TestEnv Env, BibleViewModel Bible)> OpenAsync(string language = "en", string bibleLanguage = "en")
    {
        TestEnv env = await TestEnv.CreateAsync(language: language);
        await BibleTestData.InstallDemoAsync(env.Db, language: bibleLanguage);
        BibleViewModel bible = env.Main.Bible;
        await bible.RefreshTranslationsAsync();
        env.Ui.Post(() => bible.SelectedTranslation = bible.Translations.Single(b => b.TranslationId == "DEMO"));
        await TestEnv.WaitForAsync(() => bible.Books.Count == 4);
        return (env, bible);
    }

    private static async Task TypeAsync(BibleViewModel bible, string reference)
    {
        bible.ReferenceText = reference;
        await bible.LookupAsync();
    }

    private static int[] Selected(BibleViewModel bible) => [.. bible.Verses.Where(v => v.IsSelected).Select(v => v.Number)];

    [Fact]
    public async Task The_workspace_is_built_and_Ctrl_3_opens_it_without_changing_what_is_live()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await env.Main.Workspace.AddItemAsync(new SongItem(env.Song1, "Standard"));
        string item = env.Show.State.Service!.Items[0].ItemId;
        env.Show.Execute(new SlideGoto(item, 1), CommandOrigin.Operator);
        SlideRef? live = env.Show.State.Live;

        Assert.True(env.Main.BibleWorkspace.IsAvailable);
        int focusAsked = 0;
        env.Main.Bible.ReferenceFocusRequested += () => focusAsked++;
        env.Main.Handle(new KeyAction(KeyCommand.WorkspaceBible));
        Assert.True(env.Main.IsBibleWorkspace);
        Assert.Equal(1, focusAsked);
        Assert.Equal(live, env.Show.State.Live);
    }

    [Fact]
    public async Task A_typed_reference_shows_the_passage_as_slides_and_marks_book_chapter_and_verses()
    {
        (TestEnv env, BibleViewModel bible) = await OpenAsync();
        await using (env)
        {
            long seq = env.Show.State.Seq;
            await TypeAsync(bible, "joh 3:16-18");
            Assert.Equal("John 3:16–18", bible.PassageTitle);
            Assert.Equal("John 3:16–18", bible.ReferenceText);
            Assert.Equal(new BibleReference(43, 3, 16, 3, 18), bible.CurrentReference);
            Assert.True(bible.HasPassage);
            Assert.NotEmpty(bible.Slides);
            Assert.Contains("16 Invented sentence 43.3.16", bible.Slides[0].Slide.Text, StringComparison.Ordinal);
            Assert.Contains("verses: 3", bible.PassageSubtitle, StringComparison.Ordinal);
            Assert.Equal(43, bible.SelectedBook!.Number);
            Assert.Equal(4, bible.Chapters.Count);
            Assert.Equal(3, bible.Chapters.Single(c => c.IsSelected).Number);
            Assert.Equal(20, bible.Verses.Count);
            Assert.Equal([16, 17, 18], Selected(bible));
            Assert.Equal(string.Empty, bible.Feedback);

            // Looking up is not a live action: the show state did not move.
            Assert.Equal(seq, env.Show.State.Seq);

            // The slides are drawn in the current (default) theme.
            Assert.Same(env.Main.Themes.Default, bible.Slides[0].Theme);
        }
    }

    /// <summary>Acceptance: typing a reference and pressing Enter shows the passage within 50 ms on a full Bible.</summary>
    [Fact]
    public async Task A_reference_is_shown_within_50_ms_on_a_full_size_Bible()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await BibleTestData.InstallFullSizeAsync(env.Db);
        BibleViewModel bible = env.Main.Bible;
        await bible.RefreshTranslationsAsync();
        env.Ui.Post(() => bible.SelectedTranslation = bible.Translations.Single(b => b.TranslationId == "FULL"));
        await TestEnv.WaitForAsync(() => bible.Books.Count == BibleBooks.Count);
        Assert.Equal(30888, await env.Db.Bibles.CountVersesAsync("FULL"));

        // A busy build machine can make a lookup slow: the typical lookup of a round has to be inside the limit, and a round
        // that was disturbed may be repeated twice.
        string[] references = ["Revelation 18:1-26", "Genesis 1:1-5", "Psalms 9", "John 3:16-4:5", "Malachi 17:20-18:26", "Romans 8"];
        var report = new List<string>();
        for (int round = 0; round < 3; round++)
        {
            var times = new List<double>();
            foreach (string reference in references)
            {
                var watch = Stopwatch.StartNew();
                await TypeAsync(bible, reference);
                watch.Stop();
                Assert.True(bible.HasPassage && !bible.FeedbackIsError, reference + ": " + bible.Feedback);
                times.Add(watch.Elapsed.TotalMilliseconds);
            }

            report.Add(string.Join(", ", times.Select(t => t.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture))));
            if (times.Order().ElementAt(times.Count / 2) <= 50)
            {
                return;
            }
        }

        Assert.Fail("Lookups took (ms), per round: " + string.Join(" | ", report));
    }

    [Fact]
    public async Task A_range_across_chapters_works()
    {
        (TestEnv env, BibleViewModel bible) = await OpenAsync();
        await using (env)
        {
            await TypeAsync(bible, "John 3:18-4:2");
            Assert.True(bible.HasPassage);
            Assert.Equal(new BibleReference(43, 3, 18, 4, 2), bible.CurrentReference);
            Assert.Equal("John 3:18–4:2", bible.PassageTitle);
            Assert.Contains("verses: 5", bible.PassageSubtitle, StringComparison.Ordinal);
            string all = string.Join('\n', bible.Slides.Select(s => s.Slide.Text));
            Assert.Contains("43.3.18", all, StringComparison.Ordinal);
            Assert.Contains("43.4.2 ", all, StringComparison.Ordinal);
            Assert.DoesNotContain("43.3.17", all, StringComparison.Ordinal);
            Assert.DoesNotContain("43.4.3 ", all, StringComparison.Ordinal);

            // The verse list shows the first chapter of the range, with the verses of the passage marked.
            Assert.Equal(3, bible.Chapters.Single(c => c.IsSelected).Number);
            Assert.Equal([18, 19, 20], Selected(bible));

            // Whole chapters as a range.
            await TypeAsync(bible, "Gen 1-2");
            Assert.Equal("Genesis 1–2", bible.PassageTitle);
            Assert.Contains("verses: 20", bible.PassageSubtitle, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("John 3:18-99", "John 3:18–20")]
    [InlineData("John 4:1-20", "John 4")]
    [InlineData("John 3-9", "John 3–4")]
    [InlineData("Jude 3-5", "Jude 1:3–5")]
    [InlineData("Jude 1:1-99", "Jude 1:1–25")]
    [InlineData("Ps 2", "Psalms 2")]
    public async Task An_end_past_the_last_verse_or_chapter_is_brought_back(string typed, string shown)
    {
        (TestEnv env, BibleViewModel bible) = await OpenAsync();
        await using (env)
        {
            await TypeAsync(bible, typed);
            Assert.Equal(shown, bible.PassageTitle);
            Assert.False(bible.FeedbackIsError);
        }
    }

    [Theory]
    [InlineData("not a reference", "This is not a Bible reference. Type for example: John 3:16-21")]
    [InlineData("Romans 8", "Romans is not in this translation.")]
    [InlineData("John 5:1", "That chapter does not exist: the last chapter of John in this translation is 4.")]
    [InlineData("John 3:21", "That verse does not exist: the last verse of John 3 in this translation is 20.")]
    public async Task A_reference_that_cannot_be_shown_is_refused_with_a_clear_message(string typed, string message)
    {
        (TestEnv env, BibleViewModel bible) = await OpenAsync();
        await using (env)
        {
            await TypeAsync(bible, "John 3:16");
            await TypeAsync(bible, typed);
            Assert.Equal(message, bible.Feedback);
            Assert.True(bible.FeedbackIsError);

            // The passage that was shown stays, and can still be added.
            Assert.Equal("John 3:16", bible.PassageTitle);
            Assert.Equal(new BibleReference(43, 3, 16, 3, 16), bible.CurrentReference);
            Assert.True(bible.HasPassage);
        }
    }

    [Fact]
    public async Task A_passage_that_is_too_long_is_refused_with_a_clear_message()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await BibleTestData.InstallFullSizeAsync(env.Db);
        BibleViewModel bible = env.Main.Bible;
        await bible.RefreshTranslationsAsync();
        env.Ui.Post(() => bible.SelectedTranslation = bible.Translations.Single(b => b.TranslationId == "FULL"));
        await TestEnv.WaitForAsync(() => bible.Books.Count == BibleBooks.Count);
        await TypeAsync(bible, "Genesis 1-9");
        Assert.Equal("This passage has 234 verses. Choose at most 200 verses at a time.", bible.Feedback);
        Assert.True(bible.FeedbackIsError);
        Assert.False(bible.HasPassage);

        await TypeAsync(bible, "Genesis 1:1-8:18");
        Assert.True(bible.HasPassage);
        Assert.Contains("verses: 200", bible.PassageSubtitle, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Clicking_a_book_a_chapter_and_verses_and_shift_clicking_a_range()
    {
        (TestEnv env, BibleViewModel bible) = await OpenAsync();
        await using (env)
        {
            // A book: its first chapter.
            bible.SelectedBook = bible.Books.Single(b => b.Number == 43);
            await TestEnv.WaitForAsync(() => bible.PassageTitle == "John 1");
            Assert.Equal(4, bible.Chapters.Count);

            // A chapter: the whole chapter.
            await bible.SelectChapterCommand.ExecuteAsync(bible.Chapters[2]);
            Assert.Equal("John 3", bible.PassageTitle);
            Assert.Equal(20, Selected(bible).Length);

            // A verse: that verse alone.
            await bible.SelectVerseAsync(16, extend: false);
            Assert.Equal("John 3:16", bible.PassageTitle);
            Assert.Equal([16], Selected(bible));

            // Shift+click: from the verse clicked before up to this one, in either direction.
            await bible.SelectVerseAsync(19, extend: true);
            Assert.Equal("John 3:16–19", bible.PassageTitle);
            Assert.Equal([16, 17, 18, 19], Selected(bible));
            await bible.SelectVerseAsync(14, extend: true);
            Assert.Equal("John 3:14–16", bible.PassageTitle);
            Assert.Equal([14, 15, 16], Selected(bible));

            // Verses 1 to the last, clicked, stay a range of verses: the next click extends from verse 1.
            await bible.SelectVerseAsync(1, extend: false);
            await bible.SelectVerseAsync(20, extend: true);
            Assert.Equal(new BibleReference(43, 3, 1, 3, 20), bible.CurrentReference);
            Assert.Equal(20, Selected(bible).Length);

            // A single-chapter book.
            bible.SelectedBook = bible.Books.Single(b => b.Number == 65);
            await TestEnv.WaitForAsync(() => bible.PassageTitle == "Jude 1:1–25");
            Assert.Single(bible.Chapters);
            Assert.Equal(25, bible.Verses.Count);

            // Picking verses in the chapter that is shown keeps the rows (and the keyboard focus on them).
            BibleVerseRow third = bible.Verses[2];
            await bible.SelectVerseAsync(3, extend: false);
            Assert.Same(third, bible.Verses[2]);
            Assert.True(third.IsSelected);
            Assert.Equal([3], Selected(bible));
        }
    }

    [Fact]
    public async Task Previous_and_next_step_by_chapter_or_by_the_same_number_of_verses()
    {
        (TestEnv env, BibleViewModel bible) = await OpenAsync();
        await using (env)
        {
            Assert.False(bible.NextPassageCommand.CanExecute(null));

            await TypeAsync(bible, "John 3");
            await bible.NextPassageCommand.ExecuteAsync(null);
            Assert.Equal("John 4", bible.PassageTitle);
            await bible.NextPassageCommand.ExecuteAsync(null);
            Assert.Equal("Jude 1:1–25", bible.PassageTitle);
            await bible.NextPassageCommand.ExecuteAsync(null);
            Assert.Equal("Jude 1:1–25", bible.PassageTitle);
            Assert.Equal("This is the last passage of this translation.", bible.Feedback);
            Assert.False(bible.FeedbackIsError);
            await bible.PreviousPassageCommand.ExecuteAsync(null);
            Assert.Equal("John 4", bible.PassageTitle);

            // Verses step by their own length and go on into the next chapter and the next book.
            await TypeAsync(bible, "John 3:16-18");
            await bible.NextPassageCommand.ExecuteAsync(null);
            Assert.Equal("John 3:19–20", bible.PassageTitle);
            await bible.NextPassageCommand.ExecuteAsync(null);
            Assert.Equal("John 4:1–2", bible.PassageTitle);
            await bible.PreviousPassageCommand.ExecuteAsync(null);
            Assert.Equal("John 3:19–20", bible.PassageTitle);
            await bible.PreviousPassageCommand.ExecuteAsync(null);
            Assert.Equal("John 3:17–18", bible.PassageTitle);

            await TypeAsync(bible, "Gen 1:1-3");
            await bible.PreviousPassageCommand.ExecuteAsync(null);
            Assert.Equal("Genesis 1:1–3", bible.PassageTitle);
            Assert.Equal("This is the first passage of this translation.", bible.Feedback);

            // A range across chapters steps to the chapter after it.
            await TypeAsync(bible, "Gen 3:8-10");
            await bible.NextPassageCommand.ExecuteAsync(null);
            Assert.Equal("Psalms 1:1–3", bible.PassageTitle);
            await TypeAsync(bible, "John 2:19-3:2");
            await bible.NextPassageCommand.ExecuteAsync(null);
            Assert.Equal("John 4", bible.PassageTitle);
        }
    }

    [Fact]
    public async Task Add_to_service_appends_the_passage_and_leaves_the_live_slide_alone()
    {
        (TestEnv env, BibleViewModel bible) = await OpenAsync();
        await using (env)
        {
            Assert.False(bible.AddToServiceCommand.CanExecute(null));
            (string song, _, _) = await env.BuildServiceAsync();
            env.Show.Execute(new SlideGoto(song, 1), CommandOrigin.Operator);
            SlideRef? live = env.Show.State.Live;
            env.Main.SelectWorkspace(WorkspaceKind.Bible);

            await TypeAsync(bible, "John 3:16-18");
            Assert.True(bible.AddToServiceCommand.CanExecute(null));
            await bible.AddToServiceCommand.ExecuteAsync(null);

            Service service = env.Main.Workspace.Current!;
            Assert.Equal(4, service.Items.Count);
            BiblePassageItem added = Assert.IsType<BiblePassageItem>(service.Items[^1]);
            Assert.Equal("DEMO", added.TranslationId);
            Assert.Equal(new BibleReference(43, 3, 16, 3, 18), added.Reference);
            Assert.Equal(live, env.Show.State.Live);
            Assert.True(env.Main.IsBibleWorkspace);
            Assert.Equal("John 3:16–18 was added to the service.", bible.Feedback);

            // The item has its slides in the service.
            OutlineItem outline = env.Show.State.Service!.Items[^1];
            Assert.Null(outline.Problem);
            Assert.True(outline.SlideCount > 0);
        }
    }

    [Fact]
    public async Task Show_now_adds_the_passage_after_the_live_item_and_puts_it_live()
    {
        (TestEnv env, BibleViewModel bible) = await OpenAsync();
        await using (env)
        {
            (string song, string passage, string text) = await env.BuildServiceAsync();
            env.Show.Execute(new SlideGoto(song, 1), CommandOrigin.Operator);
            env.Main.SelectWorkspace(WorkspaceKind.Bible);

            await TypeAsync(bible, "Psalms 2:1-3");
            await bible.ShowNowCommand.ExecuteAsync(null);

            Service service = env.Main.Workspace.Current!;
            Assert.Equal(4, service.Items.Count);
            Assert.Equal([song, service.Items[1].Id, passage, text], service.Items.Select(i => i.Id));
            BiblePassageItem added = Assert.IsType<BiblePassageItem>(service.Items[1]);
            SlideRef live = env.Show.State.Live!;
            Assert.Equal(added.Id, live.ItemId);
            Assert.Equal(0, live.Index);
            Assert.Contains("Invented sentence 19.2.1", live.Slide.Text, StringComparison.Ordinal);

            // The operator pages on in the Show workspace, where the slides of the live item are.
            Assert.True(env.Main.IsShowWorkspace);
            Assert.Equal(added.Id, env.Main.Grid.ItemId);
        }
    }

    [Fact]
    public async Task Show_now_with_nothing_live_adds_the_passage_at_the_end()
    {
        (TestEnv env, BibleViewModel bible) = await OpenAsync();
        await using (env)
        {
            await env.BuildServiceAsync();
            Assert.Null(env.Show.State.Live);
            await TypeAsync(bible, "Jude 3");
            await bible.ShowNowCommand.ExecuteAsync(null);
            Service service = env.Main.Workspace.Current!;
            Assert.IsType<BiblePassageItem>(service.Items[^1]);
            Assert.Equal(service.Items[^1].Id, env.Show.State.Live!.ItemId);
        }
    }

    [Fact]
    public async Task Without_a_Bible_there_is_one_sentence_and_a_button_to_the_import_page()
    {
        await using TestEnv env = await TestEnv.CreateAsync(seed: false);
        BibleViewModel bible = env.Main.Bible;
        await bible.RefreshTranslationsAsync();
        Assert.True(bible.ShowEmpty);
        Assert.False(bible.ShowLookup);
        Assert.False(bible.HasTranslations);

        bible.OpenImportCommand.Execute(null);
        Assert.IsType<SettingsViewModel>(env.Screens.Shown[^1]);

        // The other way to a Bible: the download page, in the same workspace.
        bible.OpenDownloadsCommand.Execute(null);
        Assert.True(bible.IsDownloadsOpen);
        Assert.False(bible.ShowEmpty);
        bible.CloseDownloadsCommand.Execute(null);
        Assert.True(bible.ShowEmpty);
    }

    [Fact]
    public async Task The_workspace_follows_the_library_and_remembers_the_translation()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        BibleViewModel bible = env.Main.Bible;
        await env.WaitForUiAsync(() => bible.Translations.Count == 1);
        Assert.Equal("TST", bible.SelectedTranslation!.TranslationId);
        Assert.Equal("Synthetic test data", bible.LicenceNote);
        Assert.True(bible.HasLicenceNote);

        // An import elsewhere (the settings) refreshes the library panel; the workspace follows without being told.
        await BibleTestData.InstallDemoAsync(env.Db, licenceNote: BibleTestData.CcNote);
        await env.Main.Library.RefreshBiblesAsync();
        await env.WaitForUiAsync(() => bible.Translations.Count == 2);
        Assert.Equal("TST", bible.SelectedTranslation!.TranslationId);

        // Another translation: the same passage in it, its licence note on screen, and the choice is remembered.
        await TypeAsync(bible, "John 3:16-17");
        Assert.Contains("invented verse sixteen", bible.Slides[0].Slide.Text, StringComparison.Ordinal);
        env.Ui.Post(() => bible.SelectedTranslation = bible.Translations.Single(b => b.TranslationId == "DEMO"));
        await env.WaitForUiAsync(() => bible.Slides.Count > 0 && bible.Slides[0].Slide.Text.Contains("43.3.16", StringComparison.Ordinal));
        Assert.Equal("John 3:16–17", bible.PassageTitle);
        Assert.Equal(BibleTestData.CcNote, bible.LicenceNote);
        await TestEnv.WaitForAsync(() => env.Db.Settings.GetAsync(BibleViewModel.TranslationSetting).Result == "DEMO");

        var again = new BibleViewModel(env.Db, env.Main.Workspace, env.Show, env.Main.Themes, env.Prefs, new ImmediateUiDispatcher(), _ => { });
        await again.RefreshTranslationsAsync();
        Assert.Equal("DEMO", again.SelectedTranslation!.TranslationId);
        again.Dispose();
    }

    [Fact]
    public async Task The_last_of_several_quick_choices_is_the_one_that_is_remembered()
    {
        (TestEnv env, BibleViewModel bible) = await OpenAsync();
        await using (env)
        {
            Bible demo = bible.Translations.Single(b => b.TranslationId == "DEMO");
            Bible other = bible.Translations.Single(b => b.TranslationId == "TST");
            for (int round = 0; round < 10; round++)
            {
                foreach (Bible choice in new[] { other, demo, other, demo, other, demo })
                {
                    env.Ui.Post(() => bible.SelectedTranslation = choice);
                }

                await TestEnv.WaitForAsync(() => env.Db.Settings.GetAsync(BibleViewModel.TranslationSetting).Result == "DEMO");
                await Task.Delay(50); // an older choice must not arrive after it
                Assert.Equal("DEMO", await env.Db.Settings.GetAsync(BibleViewModel.TranslationSetting));
            }
        }
    }

    [Fact]
    public async Task A_German_translation_shows_German_names_and_takes_the_German_notation()
    {
        (TestEnv env, BibleViewModel bible) = await OpenAsync(language: "nl", bibleLanguage: "de");
        await using (env)
        {
            Assert.Equal(BibleBooks.Name(1, "de"), bible.Books[0].Name);
            await TypeAsync(bible, "Johannes 3,16-18");
            Assert.Equal(BibleBooks.Name(43, "de") + " 3,16–18", bible.PassageTitle);
            Assert.Equal([16, 17, 18], Selected(bible));

            // Messages are in the language of the interface (Dutch here).
            await TypeAsync(bible, "Johannes 9");
            Assert.Equal(Loc.Format("Bible.ChapterMissing", BibleBooks.Name(43, "de"), 4), bible.Feedback);
            Assert.StartsWith("Dat hoofdstuk bestaat niet", bible.Feedback, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_outline_knows_books_chapters_and_last_verses()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        await BibleTestData.InstallDemoAsync(env.Db);
        BibleOutline outline = await env.Db.Bibles.GetOutlineAsync("DEMO");
        Assert.Equal([1, 19, 43, 65], outline.Books);
        Assert.Equal(4, outline.ChapterCount(43));
        Assert.Equal(20, outline.LastVerse(43, 4));
        Assert.Equal(0, outline.LastVerse(43, 5));
        Assert.Equal(0, outline.ChapterCount(45));
        Assert.Equal(43, outline.NeighbourBook(19, 1));
        Assert.Equal(1, outline.NeighbourBook(19, -1));
        Assert.Equal(0, outline.NeighbourBook(65, 1));
        Assert.Empty((await env.Db.Bibles.GetOutlineAsync("NONE")).Books);

        // The seeded test translation only has John 3:16-19: chapters 1 and 2 are missing.
        BibleOutline partial = await env.Db.Bibles.GetOutlineAsync("TST");
        Assert.Equal(3, partial.ChapterCount(43));
        Assert.Equal(0, partial.LastVerse(43, 1));
        Assert.Equal(19, partial.LastVerse(43, 3));
        Assert.False(BibleViewModel.TryResolve(partial, BibleReference.Parse("John 1"), "en", out _, out string error));
        Assert.NotEmpty(error);
        Assert.Null(BibleViewModel.Neighbour(partial, BibleReference.Parse("John 3"), -1));
    }

    /// <summary>"Jude 1" reads back as verse 1, so a whole single-chapter book is stored with its verses.</summary>
    [Fact]
    public async Task A_whole_single_chapter_book_is_still_whole_after_the_service_is_saved_and_opened_again()
    {
        (TestEnv env, BibleViewModel bible) = await OpenAsync();
        await using (env)
        {
            bible.SelectedBook = bible.Books.Single(b => b.Number == 65);
            await TestEnv.WaitForAsync(() => bible.HasPassage && bible.CurrentReference!.Book == 65);
            Assert.Equal(new BibleReference(65, 1, 1, 1, 25), bible.CurrentReference);
            await bible.AddToServiceCommand.ExecuteAsync(null);

            Service stored = (await env.Db.Services.GetAsync(env.Main.Workspace.Current!.Id))!;
            BiblePassageItem item = Assert.IsType<BiblePassageItem>(stored.Items[^1]);
            Assert.Equal(new BibleReference(65, 1, 1, 1, 25), item.Reference);

            // Enter on the reference as it is shown gives the same passage again.
            await TypeAsync(bible, bible.ReferenceText);
            Assert.Equal(new BibleReference(65, 1, 1, 1, 25), bible.CurrentReference);
            Assert.Contains("verses: 25", bible.PassageSubtitle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Another_translation_without_the_passage_shows_nothing_of_the_first_translation()
    {
        (TestEnv env, BibleViewModel bible) = await OpenAsync();
        await using (env)
        {
            // The seeded translation TST only has John 3:16-19.
            await TypeAsync(bible, "Genesis 1:1-3");
            Assert.True(bible.HasPassage);
            env.Ui.Post(() => bible.SelectedTranslation = bible.Translations.Single(b => b.TranslationId == "TST"));
            await TestEnv.WaitForAsync(() => bible.Books.Count == 1 && bible.FeedbackIsError);
            Assert.False(bible.HasPassage);
            Assert.Empty(bible.Slides);
            Assert.Null(bible.CurrentReference);
            Assert.Equal(string.Empty, bible.PassageTitle);
            Assert.False(bible.ShowNowCommand.CanExecute(null));
            Assert.False(bible.AddToServiceCommand.CanExecute(null));
            Assert.Equal("Genesis is not in this translation.", bible.Feedback);

            // A book whose first chapters are missing opens on the first chapter it has.
            bible.SelectedBook = bible.Books.Single();
            await TestEnv.WaitForAsync(() => bible.HasPassage);
            Assert.Equal("John 3", bible.PassageTitle);
            Assert.Equal(3, bible.Chapters.Single(c => c.IsSelected).Number);
        }
    }

    [Fact]
    public async Task A_lookup_started_while_a_translation_loads_is_not_replaced_by_the_old_passage()
    {
        for (int i = 0; i < 20; i++)
        {
            (TestEnv env, BibleViewModel bible) = await OpenAsync();
            await using (env)
            {
                await BibleTestData.InstallDemoAsync(env.Db, "OTHER");
                await bible.RefreshTranslationsAsync();
                await TypeAsync(bible, "Genesis 1:1-3");
                env.Ui.Post(() => bible.SelectedTranslation = bible.Translations.Single(b => b.TranslationId == "OTHER"));
                await TypeAsync(bible, "John 2:5");
                await TestEnv.WaitForAsync(() => bible.Books.Count == 4);
                await Task.Delay(30);
                Assert.Equal("John 2:5", bible.PassageTitle);
                Assert.Equal(new BibleReference(43, 2, 5, 2, 5), bible.CurrentReference);
            }
        }
    }

    [Fact]
    public async Task Gaps_in_a_translation_are_stepped_over_and_a_passage_without_text_is_refused()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        // Verses 8, 9 and 11 of one chapter (a file that joins verses), and a book number PfC has no name for.
        await env.Db.Bibles.ImportVersesAsync(new Bible("GAPS", "Gaps", "en", null),
            [new(43, 1, 8, "invented eight"), new(43, 1, 9, "invented nine"), new(43, 1, 11, "invented eleven"), new(66, 1, 1, "invented last")]);
        using (var xml = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
                   "<XMLBIBLE><BIBLEBOOK bnumber=\"66\"><CHAPTER cnumber=\"1\"><VERS vnumber=\"1\">invented</VERS></CHAPTER></BIBLEBOOK>"
                   + "<BIBLEBOOK bnumber=\"67\"><CHAPTER cnumber=\"1\"><VERS vnumber=\"1\">invented extra book</VERS></CHAPTER></BIBLEBOOK></XMLBIBLE>")))
        {
            await env.Db.Bibles.ImportZefaniaAsync(xml, "EXTRA", "Extra", "en");
        }

        Assert.Equal([66], (await env.Db.Bibles.GetOutlineAsync("EXTRA")).Books);
        BibleViewModel bible = env.Main.Bible;
        await bible.RefreshTranslationsAsync();
        env.Ui.Post(() => bible.SelectedTranslation = bible.Translations.Single(b => b.TranslationId == "GAPS"));
        await TestEnv.WaitForAsync(() => bible.Books.Count == 2);

        await TypeAsync(bible, "John 1:9");
        await bible.NextPassageCommand.ExecuteAsync(null);
        Assert.Equal("John 1:11", bible.PassageTitle);
        Assert.True(bible.HasPassage);
        await bible.PreviousPassageCommand.ExecuteAsync(null);
        Assert.Equal("John 1:9", bible.PassageTitle);
        await bible.PreviousPassageCommand.ExecuteAsync(null);
        Assert.Equal("John 1:8", bible.PassageTitle);
        await bible.PreviousPassageCommand.ExecuteAsync(null);
        Assert.Equal("John 1:8", bible.PassageTitle);
        Assert.True(bible.HasPassage);
        Assert.Equal("This is the first passage of this translation.", bible.Feedback);

        // Typed: refused with a message, and what was shown stays.
        await TypeAsync(bible, "John 1:10");
        Assert.Equal("This translation has no text for John 1:10.", bible.Feedback);
        Assert.True(bible.FeedbackIsError);
        Assert.Equal("John 1:8", bible.PassageTitle);
        Assert.True(bible.NextPassageCommand.CanExecute(null));

        // The last book: Next ends with a message, not with an error.
        await TypeAsync(bible, "Revelation 1:1");
        await bible.NextPassageCommand.ExecuteAsync(null);
        Assert.Equal("This is the last passage of this translation.", bible.Feedback);
    }

    [Fact]
    public async Task A_translation_imported_again_shows_its_new_books_and_typing_is_left_alone()
    {
        (TestEnv env, BibleViewModel bible) = await OpenAsync();
        await using (env)
        {
            await TypeAsync(bible, "John 3:16");
            bible.ReferenceText = "Psa";

            // The same id, name, language and note, other content; the library panel is refreshed as the settings do after an import.
            await env.Db.Bibles.ImportVersesAsync(new Bible("DEMO", "Demo Translation DEMO", "en", "Synthetic test data"),
                [new(43, 3, 16, "invented again"), new(45, 8, 1, "invented new book")]);
            await env.Main.Bible.RefreshTranslationsAsync(contentChanged: true);
            await TestEnv.WaitForAsync(() => bible.Books.Count == 2 && bible.Slides.Count == 1 && bible.Slides[0].Slide.Text.Contains("invented again", StringComparison.Ordinal));
            Assert.Equal([43, 45], bible.Books.Select(b => b.Number));
            Assert.Equal("Psa", bible.ReferenceText);
            await TypeAsync(bible, "Romans 8:1");
            Assert.True(bible.HasPassage);
            Assert.Equal("Romans 8", bible.PassageTitle);
        }
    }
}
