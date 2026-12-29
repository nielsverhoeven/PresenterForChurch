// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Bibles;
using Pfc.Bibles.Fixtures;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;
using Pfc.Domain;
using Pfc.Show;

namespace Pfc.Desktop.Tests;

/// <summary>The "Download free Bibles" page of the Bible workspace, on a demo catalogue and a fake server (no network).</summary>
public class BibleDownloadsTests
{
    private static async Task<(TestEnv Env, BibleDownloadsViewModel Downloads, FakeBibleServer Server, BibleCatalog Catalog)> OpenAsync(
        Func<BibleCatalog, FakeBibleServer>? server = null, bool seed = true, string language = "en")
    {
        TestEnv env = await TestEnv.CreateAsync(seed: seed, language: language);
        BibleCatalog catalog = BibleTestData.Catalog();
        FakeBibleServer fake = server?.Invoke(catalog) ?? FakeBibleServer.For(catalog);
        BibleDownloadsViewModel downloads = env.Main.Bible.Downloads;
        downloads.Catalog = catalog;
        downloads.HttpFactory = fake.Client;
        env.Main.OpenBibleDownloadsCommand.Execute(null);
        await env.WaitForUiAsync(() => downloads.Groups.Count > 0);
        return (env, downloads, fake, catalog);
    }

    private static BibleDownloadRowViewModel Row(BibleDownloadsViewModel downloads, string id) =>
        downloads.Groups.SelectMany(g => g.Rows).Single(r => r.Entry.Id == id);

    [Fact]
    public async Task The_list_is_grouped_by_language_and_shows_name_scope_size_licence_note_and_what_is_installed()
    {
        (TestEnv env, BibleDownloadsViewModel downloads, FakeBibleServer server, _) = await OpenAsync();
        await using (env)
        {
            // The menu and the settings reach the page through one command, which opens the Bible workspace on it.
            Assert.True(env.Main.IsBibleWorkspace);
            Assert.True(env.Main.Bible.IsDownloadsOpen);

            Assert.Equal(["Dutch", "English", "German"], downloads.Groups.Select(g => g.LanguageName));
            Assert.Equal(["BETA", "GAMMA"], downloads.Groups[1].Rows.Select(r => r.Entry.Id));
            BibleDownloadRowViewModel alpha = Row(downloads, "ALPHA");
            Assert.Equal("Demo ALPHA", alpha.Name);
            Assert.Equal("Whole Bible · 0.0 MB · Public domain", alpha.Details);
            Assert.Equal("A note about the numbering of this demo file.", alpha.Note);
            Assert.True(alpha.HasNote);
            Assert.False(alpha.IsInstalled);
            Assert.True(alpha.CanInstall);
            Assert.Equal("New Testament · 0.0 MB · Public domain", Row(downloads, "GAMMA").Details);
            Assert.Equal("Part of the Bible · 0.0 MB · Public domain", Row(downloads, "DELTA").Details);
            Assert.Equal("Whole Bible · 0.0 MB · CC BY-SA 4.0", Row(downloads, "BETA").Details);
            Assert.False(Row(downloads, "BETA").HasNote);
            Assert.Equal("0 of 4 installed", downloads.Summary);
            Assert.Equal("Source: Demo collection. Licences checked on 2026-12-21.", downloads.SourceLine);
            Assert.Equal("4.4 MB", BibleDownloadsViewModel.Megabytes(4_613_734));

            // Listing touches the library only, never the network.
            Assert.Equal(0, server.Requests);
            Assert.False(downloads.InstallCheckedCommand.CanExecute(null));
            Assert.False(downloads.CancelCommand.CanExecute(null));

            // A translation that is in the library under a catalogue id shows as installed, with its licence note.
            await BibleTestData.InstallDemoAsync(env.Db, "BETA", licenceNote: BibleTestData.CcNote);
            await downloads.LoadAsync();
            BibleDownloadRowViewModel beta = Row(downloads, "BETA");
            Assert.True(beta.IsInstalled);
            Assert.False(beta.CanInstall);
            Assert.True(beta.HasInstalledNote);
            Assert.Equal(BibleTestData.CcNote, beta.InstalledLicenceNote);
            Assert.Equal("1 of 4 installed", downloads.Summary);
        }
    }

    [Fact]
    public async Task Installing_shows_progress_refreshes_the_Bibles_everywhere_and_shows_the_licence_note()
    {
        (TestEnv env, BibleDownloadsViewModel downloads, FakeBibleServer server, _) = await OpenAsync();
        await using (env)
        {
            // A passage of a translation that is not there yet waits in the service.
            await env.Main.Workspace.AddItemAsync(new BiblePassageItem("BETA", BibleReference.Parse("John 3:16-17")));
            Assert.NotNull(env.Show.State.Service!.Items[^1].Problem);
            long liveSeqBefore = env.Show.State.Seq;

            BibleDownloadRowViewModel beta = Row(downloads, "BETA");
            var statuses = new List<string>();
            beta.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(BibleDownloadRowViewModel.Status))
                {
                    statuses.Add(beta.Status);
                }
            };
            int changed = 0;
            downloads.BiblesChanged += () => Interlocked.Increment(ref changed);

            await downloads.InstallCommand.ExecuteAsync(beta);

            Assert.Equal(1, server.Requests);
            Assert.Equal(1, changed);
            Assert.True(beta.IsInstalled);
            Assert.False(beta.IsBusy);
            Assert.False(beta.HasError);
            Assert.False(downloads.IsInstalling);
            Assert.Equal("Done. Installed: 1.", downloads.Result);
            Assert.False(downloads.ResultIsError);
            Assert.Equal("1 of 4 installed", downloads.Summary);

            // Every stage was shown, in order, with the bytes while downloading.
            Assert.Equal(["Waiting", "Downloading: 0.0 MB of 0.0 MB", "Checking the file", "Adding to the library", "Installed", string.Empty], statuses);

            // The Creative Commons attribution is on screen: in the list and with the chosen translation.
            const string note = "CC BY-SA 4.0. Copyright Demo Translators. https://creativecommons.org/licenses/by-sa/4.0/";
            Assert.Equal(note, beta.InstalledLicenceNote);
            Assert.True(beta.HasInstalledNote);

            // The Bible workspace, the library panel and the open service follow.
            BibleViewModel bible = env.Main.Bible;
            await env.WaitForUiAsync(() => bible.Translations.Any(b => b.TranslationId == "BETA"));
            await env.WaitForUiAsync(() => env.Main.Library.Bibles.Any(b => b.TranslationId == "BETA"));
            await env.WaitForUiAsync(() => env.Show.State.Service!.Items[^1].Problem is null);
            Assert.True(env.Show.State.Service!.Items[^1].SlideCount > 0);
            env.Ui.Post(() => bible.SelectedTranslation = bible.Translations.Single(b => b.TranslationId == "BETA"));
            Assert.Equal(note, bible.LicenceNote);
            await env.WaitForUiAsync(() => bible.Books.Count == 2);
            bible.ReferenceText = "John 3:16";
            await bible.LookupAsync();
            Assert.Contains("invented sixteen", bible.Slides[0].Slide.Text, StringComparison.Ordinal);

            // Nothing went live because of the download.
            Assert.Null(env.Show.State.Live);
            Assert.True(env.Show.State.Seq >= liveSeqBefore);
        }
    }

    [Fact]
    public async Task Several_translations_install_one_after_another_and_a_failure_shows_its_message()
    {
        (TestEnv env, BibleDownloadsViewModel downloads, FakeBibleServer server, _) = await OpenAsync(c => FakeBibleServer.For(c, "GAMMA"));
        await using (env)
        {
            Row(downloads, "ALPHA").IsChecked = true;
            Row(downloads, "GAMMA").IsChecked = true;
            Row(downloads, "DELTA").IsChecked = true;
            Assert.Equal(3, downloads.CheckedCount);
            Assert.True(downloads.InstallCheckedCommand.CanExecute(null));

            await downloads.InstallCheckedCommand.ExecuteAsync(null);

            Assert.Equal(3, server.Requests);
            Assert.True(Row(downloads, "ALPHA").IsInstalled);
            Assert.True(Row(downloads, "DELTA").IsInstalled);
            BibleDownloadRowViewModel gamma = Row(downloads, "GAMMA");
            Assert.False(gamma.IsInstalled);
            Assert.True(gamma.HasError);
            Assert.False(gamma.IsBusy);

            // The message of the downloader's own exception, as it is.
            Assert.Equal("Downloading Demo GAMMA failed: the server answered 404.", gamma.Status);
            Assert.Equal("Installed: 2. Failed: 1. The library is unchanged for the failed ones.", downloads.Result);
            Assert.True(downloads.ResultIsError);
            Assert.Null(await env.Db.Bibles.GetAsync("GAMMA"));
            Assert.Equal("nl", (await env.Db.Bibles.GetAsync("ALPHA"))!.Language);

            // The failed one stays ticked and can be tried again; the installed ones are no longer ticked.
            Assert.Equal(1, downloads.CheckedCount);
            Assert.True(gamma.CanInstall);
            Assert.False(Row(downloads, "ALPHA").IsChecked);
        }
    }

    [Fact]
    public async Task A_failed_download_is_explained_in_the_language_of_the_interface()
    {
        (TestEnv env, BibleDownloadsViewModel downloads, _, _) = await OpenAsync(c => FakeBibleServer.For(c, "GAMMA"), language: "nl");
        await using (env)
        {
            Assert.Equal(["Nederlands", "Engels", "Duits"], downloads.Groups.Select(g => g.LanguageName));
            BibleDownloadRowViewModel gamma = Row(downloads, "GAMMA");

            await downloads.InstallCommand.ExecuteAsync(gamma);
            await env.WaitForUiAsync(() => !downloads.IsInstalling);

            Assert.True(gamma.HasError);
            Assert.Equal("Downloaden van Demo GAMMA is mislukt: de server antwoordde met 404.", gamma.Status);

            // A catalogue entry the tables do not know keeps the catalogue's own text.
            Assert.Equal("A note about the numbering of this demo file.", Row(downloads, "ALPHA").Note);
        }
    }

    [Fact]
    public void Every_catalogue_note_and_language_has_a_text_in_every_language()
    {
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (BibleCatalogEntry entry in BibleCatalog.Default.Translations)
        {
            expected["Bible.Language." + entry.Language] = entry.LanguageName;
            if (!string.IsNullOrWhiteSpace(entry.Note))
            {
                expected["Bible.Note." + entry.Id] = entry.Note.Trim();
            }
        }

        foreach (UiLanguage language in UiLanguages.All)
        {
            IReadOnlyDictionary<string, string> table = Loc.Table(language.Code);
            string[] missing = [.. expected.Keys.Where(k => !table.ContainsKey(k))];
            Assert.True(missing.Length == 0, $"Missing in {language.Code}: " + string.Join(", ", missing));
        }

        // English says what the catalogue says, so that a changed note or name is noticed and translated again.
        Assert.All(expected, p => Assert.Equal(p.Value, Loc.Get(p.Key, "en")));
    }

    [Fact]
    public void Every_reason_for_a_failed_download_has_a_text()
    {
        Assert.All(Enum.GetValues<BibleDownloadError>().Where(e => e != BibleDownloadError.Unknown),
            e => Assert.All(UiLanguages.All, l => Assert.NotEqual("Bible.Error." + e, Loc.Get("Bible.Error." + e, l.Code))));

        // Without a reason the downloader's own message is shown.
        Assert.Equal("Something else.", BibleDownloadsViewModel.Describe(new BibleDownloadException("Something else.")));
    }

    [Fact]
    public async Task A_running_download_can_be_cancelled_and_leaves_the_library_as_it_was()
    {
        (TestEnv env, BibleDownloadsViewModel downloads, _, BibleCatalog catalog) =
            await OpenAsync(c => FakeBibleServer.For(c).Hang(c.Find("BETA")!), seed: false);
        await using (env)
        {
            Row(downloads, "ALPHA").IsChecked = true;
            Row(downloads, "BETA").IsChecked = true;
            Row(downloads, "DELTA").IsChecked = true;
            Task run = downloads.InstallCheckedCommand.ExecuteAsync(null);
            BibleDownloadRowViewModel beta = Row(downloads, "BETA");
            await env.WaitForUiAsync(() => beta.IsDownloading);
            Assert.True(downloads.IsInstalling);
            Assert.True(downloads.CancelCommand.CanExecute(null));
            Assert.False(downloads.InstallCommand.CanExecute(Row(downloads, "GAMMA")));
            Assert.Equal("Waiting", Row(downloads, "DELTA").Status);

            // Closing the page does not stop the download; Cancel does.
            env.Main.Bible.CloseDownloadsCommand.Execute(null);
            Assert.True(downloads.IsInstalling);
            downloads.CancelCommand.Execute(null);
            await run;

            Assert.False(downloads.IsInstalling);
            Assert.False(beta.IsBusy);
            Assert.False(beta.IsInstalled);
            Assert.False(beta.HasError);
            Assert.Equal("Cancelled", beta.Status);
            Assert.Equal("Cancelled", Row(downloads, "DELTA").Status);
            Assert.Equal("Cancelled. Installed: 1.", downloads.Result);

            // What was installed before the cancel stays; the cancelled ones changed nothing.
            Assert.Equal(["ALPHA"], (await env.Db.Bibles.ListAsync()).Select(b => b.TranslationId));
            Assert.True(Row(downloads, "ALPHA").IsInstalled);
            Assert.True(downloads.InstallCommand.CanExecute(beta));
            _ = catalog;
        }
    }

    [Fact]
    public async Task The_catalogue_that_ships_is_listed_without_the_network()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        BibleDownloadsViewModel downloads = env.Main.Bible.Downloads;
        downloads.HttpFactory = () => throw new InvalidOperationException("Listing must not create an HTTP client.");
        await downloads.LoadAsync();
        Assert.Equal(BibleCatalog.Default.Translations.Count, downloads.Groups.Sum(g => g.Rows.Count));
        Assert.Equal(BibleCatalog.Default.Translations.Select(t => t.LanguageName).Distinct(), downloads.Groups.Select(g => g.LanguageName));
        Assert.All(downloads.Groups.SelectMany(g => g.Rows), r => Assert.False(string.IsNullOrWhiteSpace(r.Details)));
    }

    [Fact]
    public async Task The_live_list_is_fetched_when_it_is_chosen_searched_and_installed_from()
    {
        await using TestEnv env = await TestEnv.CreateAsync(language: "nl");
        using var web = new EbibleFixture();
        BibleDownloadsViewModel downloads = env.Main.Bible.Downloads;
        downloads.HttpFactory = web.Client;
        env.Main.OpenBibleDownloadsCommand.Execute(null);
        await env.WaitForUiAsync(() => downloads.Groups.Count > 0);
        Assert.Empty(web.Requests);

        downloads.SourceIndex = 1;
        await env.WaitForUiAsync(() => downloads.Groups.Count == 2 && !downloads.IsFetching);
        Assert.Equal(["Nederlands", "Zedlandic"], downloads.Groups.Select(g => g.LanguageName));
        BibleDownloadRowViewModel row = Row(downloads, "NLDTST");
        Assert.Equal("Nieuwe Testament · CC BY-SA 4.0", row.Details);
        Assert.Equal("Dutch Invented Text", row.Note);
        Assert.Contains("eBible.org", downloads.SourceLine, StringComparison.Ordinal);

        // A language is found under its name on the screen and in English; a hidden row that is ticked still counts.
        row.IsChecked = true;
        foreach ((string search, int groups) in new[] { ("zedlánd", 1), ("nederl", 1), ("DUTCH", 1), ("zzztst", 1), ("nothing like it", 0), (" ", 2), ("zedland", 1) })
        {
            downloads.SearchText = search;
            Assert.Equal(groups, downloads.Groups.Count);
            Assert.Equal(groups == 0, downloads.HasNoMatch);
        }

        await downloads.InstallCheckedCommand.ExecuteAsync(null);
        await env.WaitForUiAsync(() => !downloads.IsInstalling);
        Assert.True(row.IsInstalled, row.Status);
        Assert.Contains("Nobody, Inc.", row.InstalledLicenceNote, StringComparison.Ordinal);

        // Back and forth: the list is fetched once.
        downloads.SourceIndex = 0;
        downloads.SearchText = string.Empty;
        await env.WaitForUiAsync(() => downloads.Groups.Sum(g => g.Rows.Count) == BibleCatalog.Default.Translations.Count);
        downloads.SourceIndex = 1;
        await env.WaitForUiAsync(() => downloads.Groups.Count == 2);
        Assert.True(Row(downloads, "NLDTST").IsInstalled);
        Assert.Single(web.Requests, r => r.EndsWith(".csv", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_the_internet_the_live_list_says_so_and_can_be_tried_again()
    {
        await using TestEnv env = await TestEnv.CreateAsync();
        using var web = new EbibleFixture();
        web.Fail(EbibleCatalog.ListUrl.AbsoluteUri, null);
        BibleDownloadsViewModel downloads = env.Main.Bible.Downloads;
        downloads.HttpFactory = web.Client;
        env.Main.OpenBibleDownloadsCommand.Execute(null);
        await env.WaitForUiAsync(() => downloads.Groups.Count > 0);

        downloads.SourceIndex = 1;
        await env.WaitForUiAsync(() => downloads.FetchError.Length > 0);
        Assert.Equal("Downloading eBible.org failed: No route to host", downloads.FetchError);
        Assert.Empty(downloads.Groups);
        Assert.False(downloads.ShowFetching);

        // The other source is not affected by it.
        downloads.SourceIndex = 0;
        await env.WaitForUiAsync(() => downloads.Groups.Count > 0);
        Assert.Empty(downloads.FetchError);

        web.List(EbibleFixture.Row("nld", "nldtst", "Nederlands", "T", "T", "public domain", "Public Domain", 39, 27));
        downloads.SourceIndex = 1;
        await env.WaitForUiAsync(() => downloads.Groups.Count == 1 && !downloads.IsFetching);
        Assert.Empty(downloads.FetchError);
    }
}
