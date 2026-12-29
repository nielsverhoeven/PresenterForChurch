// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Pfc.Bibles;
using Pfc.Desktop.ViewModels;
using Pfc.Desktop.Views;
using Pfc.Domain;
using Pfc.Show;

namespace Pfc.Desktop.Tests;

/// <summary>The Bible workspace: looking up a passage, the state without a Bible, and the "Download free Bibles" page.</summary>
public class BibleScreenshotTests
{
    private static async Task ShowPassageAsync(TestEnv env, string language, string reference)
    {
        await BibleTestData.InstallDemoAsync(env.Db, language: language, licenceNote: BibleTestData.CcNote);
        BibleViewModel bible = env.Main.Bible;
        await bible.RefreshTranslationsAsync();
        Shots.Settle();
        env.Ui.Post(() => bible.SelectedTranslation = bible.Translations.Single(b => b.TranslationId == "DEMO"));
        await env.WaitForUiAsync(() =>
        {
            Shots.Settle();
            return bible.Books.Count == 4;
        });
        env.Main.SelectWorkspace(WorkspaceKind.Bible);
        bible.ReferenceText = reference;
        await bible.LookupAsync();
        await env.WaitForUiAsync(() =>
        {
            Shots.Settle();
            return bible.HasPassage;
        });
    }

    [AvaloniaTheory]
    [InlineData("en", "John 3:16-18")]
    [InlineData("nl", "Johannes 3:16-18")]
    [InlineData("de", "Johannes 3,16-18")]
    [InlineData("fr", "Jean 3:16-18")]
    public async Task Bible_workspace_with_a_passage(string language, string reference)
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync(language);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            SlideRef? live = env.Show.State.Live;
            await ShowPassageAsync(env, language, reference);
            Shots.Shot(window, "bible-" + language);

            Assert.True(window.BibleWorkspace.IsVisible);
            Assert.False(window.Slides.IsVisible);
            // The Live column stays visible in the Bible workspace, and what is live did not change.
            Assert.True(window.LiveColumn.IsVisible);
            Assert.Equal(live, env.Show.State.Live);
            Assert.Equal(3, env.Main.Bible.Verses.Count(v => v.IsSelected));
            // The licence note of the translation is on screen (Creative Commons attribution).
            TextBlock licence = window.BibleWorkspace.FindControl<TextBlock>("LicenceText")!;
            Assert.True(licence.IsEffectivelyVisible);
            Assert.True(licence.Bounds.Width > 100);
            // The buttons of the bar fit.
            Button showNow = window.BibleWorkspace.FindControl<Button>("ShowNowButton")!;
            Assert.True(showNow.IsEffectivelyVisible);
            Assert.True(showNow.TranslatePoint(new Point(showNow.Bounds.Width, 0), window.BibleWorkspace) is { } end && end.X <= window.BibleWorkspace.Bounds.Width + 0.5);
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("de")]
    public async Task Bible_workspace_on_a_laptop(string language)
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync(language, Shots.Narrow.Width, Shots.Narrow.Height);
        await using (env)
        {
            await Shots.BuildDemoServiceAsync(env);
            await ShowPassageAsync(env, language, "Gen 2:3-3:4");
            Shots.Shot(window, "bible-narrow-" + language);

            // Nothing of the bar falls outside the workspace.
            Control workspace = window.BibleWorkspace;
            foreach (string name in new[] { "TranslationBox", "ReferenceBox", "AddButton", "ShowNowButton", "DownloadsButton" })
            {
                Control control = workspace.FindControl<Control>(name)!;
                Avalonia.Point? topRight = control.TranslatePoint(new Avalonia.Point(control.Bounds.Width, 0), workspace);
                Assert.True(topRight is { } p && p.X <= workspace.Bounds.Width + 0.5, $"{name} ends at {topRight?.X} of {workspace.Bounds.Width}");
            }

            // A refused reference shows its message under the bar.
            env.Main.Bible.ReferenceText = "John 9";
            await env.Main.Bible.LookupAsync();
            Shots.Settle();
            Assert.True(workspace.FindControl<TextBlock>("FeedbackText")!.IsEffectivelyVisible);
            Shots.Shot(window, "bible-narrow-refused-" + language);
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("nl")]
    public async Task Bible_workspace_without_a_Bible(string language)
    {
        Pfc.Desktop.Resources.Loc.SetLanguage(language);
        var window = new MainWindow { Width = 1600, Height = 900 };
        TestEnv env = await TestEnv.CreateAsync(seed: false, language: language,
            factory: (host, prefs, screens, picker) => new MainViewModel(host, prefs, new Pfc.Desktop.Services.AvaloniaUiDispatcher(), screens, picker));
        await using (env)
        {
            window.DataContext = env.Main;
            window.Show();
            env.Main.SelectWorkspace(WorkspaceKind.Bible);
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return env.Main.Bible.ShowEmpty;
            });
            Shots.Shot(window, "bible-empty-" + language);
            Assert.True(window.BibleWorkspace.FindControl<Control>("EmptyPanel")!.IsEffectivelyVisible);
            Assert.True(window.BibleWorkspace.FindControl<Button>("EmptyImportButton")!.IsEffectivelyVisible);
            Assert.False(window.BibleWorkspace.FindControl<Control>("ReferenceBox")!.IsEffectivelyVisible);
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("en", 1600, 900)]
    [InlineData("nl", 1600, 900)]
    [InlineData("de", 1000, 700)]
    [InlineData("fr", 1600, 900)]
    public async Task Download_free_Bibles_page(string language, int width, int height)
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync(language, width, height);
        await using (env)
        {
            // The catalogue that ships with the application; one of its translations is in the library (invented text) and one is busy.
            BibleDownloadsViewModel downloads = env.Main.Bible.Downloads;
            downloads.HttpFactory = () => throw new InvalidOperationException("No network in a screenshot test.");
            BibleCatalogEntry cc = BibleCatalog.Default.Translations.First(t => !t.IsPublicDomain);
            await env.Db.Bibles.ImportVersesAsync(new Bible(cc.Id, cc.Name, cc.Language, cc.LicenceNote), [new BibleVerse(1, 1, 1, "Invented sentence.")]);
            env.Main.OpenBibleDownloadsCommand.Execute(null);
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return downloads.Groups.Count > 0;
            });
            BibleDownloadRowViewModel[] rows = [.. downloads.Groups.SelectMany(g => g.Rows)];
            Assert.True(rows.Single(r => r.Entry.Id == cc.Id).HasInstalledNote);
            rows[0].IsChecked = true;
            BibleDownloadRowViewModel busy = rows.First(r => !r.IsInstalled && r.Entry.Id != rows[0].Entry.Id);
            busy.IsBusy = true;
            busy.IsDownloading = true;
            busy.Progress = 42;
            busy.Status = Pfc.Desktop.Resources.Loc.Format("Bible.Download.Downloading", BibleDownloadsViewModel.Megabytes(busy.Entry.Bytes * 42 / 100), BibleDownloadsViewModel.Megabytes(busy.Entry.Bytes));
            Shots.Settle();
            Shots.Shot(window, "bible-downloads-" + language);

            Assert.True(window.BibleWorkspace.FindControl<Control>("DownloadsPage")!.IsEffectivelyVisible);
            Assert.True(window.LiveColumn.IsVisible || env.Main.IsNarrow);
            Control close = window.BibleWorkspace.FindControl<Control>("CloseDownloadsButton")!;
            Avalonia.Point? right = close.TranslatePoint(new Avalonia.Point(close.Bounds.Width, 0), window.BibleWorkspace);
            Assert.True(right is { } p && p.X <= window.BibleWorkspace.Bounds.Width + 0.5);
            busy.IsBusy = false;

            // The installed translation, lower in the list, with its attribution and a mark that it is installed.
            // The search brings it into view: rows out of sight are not built.
            downloads.SearchText = cc.Id;
            Shots.Settle();
            ItemsControl groups = window.BibleWorkspace.FindControl<ItemsControl>("DownloadGroups")!;
            Border installed = groups.GetVisualDescendants().OfType<Border>()
                .First(b => b.Classes.Contains("bibleDownload") && b.DataContext is BibleDownloadRowViewModel { IsInstalled: true });
            installed.BringIntoView();
            Shots.Settle();
            Assert.Contains(installed.GetVisualDescendants().OfType<Pfc.Desktop.Controls.Icon>(), i => i.IsEffectivelyVisible);
            Assert.Contains(installed.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Any(r => r.Text == cc.LicenceNote) == true);
            Shots.Shot(window, "bible-downloads-installed-" + language);
            window.Close();
        }
    }

    /// <summary>The live list, as long as the real one: only the languages in view are built.</summary>
    [AvaloniaTheory]
    [InlineData("en", 1600, 900)]
    [InlineData("nl", 1000, 700)]
    public async Task Download_page_with_the_live_list(string language, int width, int height)
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync(language, width, height);
        await using (env)
        {
            using var web = new Pfc.Bibles.Fixtures.EbibleFixture();
            string[] rows = [.. Enumerable.Range(0, 450).Select(i => Pfc.Bibles.Fixtures.EbibleFixture.Row(
                i < 40 ? "eng" : "" + (char)('a' + (i / 26)) + (char)('a' + (i % 26)) + "z", "demo" + i, "Language " + i, "Invented translation " + i,
                "Invented " + i, "public domain", "Public Domain", 39, 27))];
            web.List(rows);
            BibleDownloadsViewModel downloads = env.Main.Bible.Downloads;
            downloads.HttpFactory = web.Client;
            env.Main.OpenBibleDownloadsCommand.Execute(null);
            window.BibleWorkspace.FindControl<ComboBox>("DownloadSourceBox")!.SelectedIndex = 1;
            await env.WaitForUiAsync(() =>
            {
                Shots.Settle();
                return downloads.Groups.Sum(g => g.Rows.Count) == rows.Length;
            });
            Shots.Settle();
            Shots.Shot(window, "bible-downloads-live-" + language);

            ScrollViewer scroll = window.BibleWorkspace.FindControl<ScrollViewer>("DownloadScroll")!;
            int Built() => scroll.GetVisualDescendants().OfType<Border>().Count(b => b.Classes.Contains("bibleDownload") && b.IsEffectivelyVisible);
            Assert.InRange(Built(), 2, 100);
            scroll.ScrollToEnd();
            Shots.Settle();
            scroll.ScrollToEnd();
            Shots.Settle();
            Assert.InRange(Built(), 2, 100);
            Shots.Shot(window, "bible-downloads-live-end-" + language);
            window.Close();
        }
    }

    /// <summary>The real window: Ctrl+3, type a reference, Enter; then a click and a Shift+click on verses.</summary>
    [AvaloniaFact]
    public async Task Typing_a_reference_with_Enter_and_shift_clicking_verses_in_the_window()
    {
        (TestEnv env, MainWindow window, _) = await Shots.OpenAsync("en");
        await using (env)
        {
            await BibleTestData.InstallDemoAsync(env.Db);
            BibleViewModel bible = env.Main.Bible;
            await bible.RefreshTranslationsAsync();
            Shots.Settle();
            env.Ui.Post(() => bible.SelectedTranslation = bible.Translations.Single(b => b.TranslationId == "DEMO"));
            await WaitAsync(() => bible.Books.Count == 4);

            window.KeyPressQwerty(PhysicalKey.Digit3, RawInputModifiers.Control);
            window.KeyReleaseQwerty(PhysicalKey.Digit3, RawInputModifiers.Control);
            await WaitAsync(() => env.Main.IsBibleWorkspace);
            TextBox reference = window.BibleWorkspace.FindControl<TextBox>("ReferenceBox")!;
            await WaitAsync(() => reference.IsFocused);

            // Typing in the field does not page the live slide, and Enter shows the passage.
            long seq = env.Show.State.Seq;
            window.KeyTextInput("John 3:5");
            Shots.Settle();
            Assert.Equal("John 3:5", bible.ReferenceText);
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await WaitAsync(() => bible.PassageTitle == "John 3:5");
            Assert.Equal(seq, env.Show.State.Seq);

            // A click on verse 2, then Shift+click on verse 4.
            ItemsControl verses = window.BibleWorkspace.FindControl<ItemsControl>("VerseList")!;
            Point Centre(int verse)
            {
                Control row = verses.ContainerFromIndex(verse - 1)!;
                return row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;
            }

            window.MouseDown(Centre(2), MouseButton.Left);
            window.MouseUp(Centre(2), MouseButton.Left);
            await WaitAsync(() => bible.PassageTitle == "John 3:2");
            window.MouseDown(Centre(4), MouseButton.Left, RawInputModifiers.Shift);
            window.MouseUp(Centre(4), MouseButton.Left, RawInputModifiers.Shift);
            await WaitAsync(() => bible.PassageTitle == "John 3:2–4");
            Assert.Equal([2, 3, 4], bible.Verses.Where(v => v.IsSelected).Select(v => v.Number));

            // Without Shift the next click starts again.
            window.MouseDown(Centre(6), MouseButton.Left);
            window.MouseUp(Centre(6), MouseButton.Left);
            await WaitAsync(() => bible.PassageTitle == "John 3:6");
            window.Close();
        }
    }

    private static Task WaitAsync(Func<bool> condition) => TestEnv.WaitForAsync(() =>
    {
        Shots.Settle();
        return condition();
    });
}
