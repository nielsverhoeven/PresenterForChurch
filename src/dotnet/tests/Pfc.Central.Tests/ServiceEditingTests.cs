// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Text;
using Pfc.Central.Resources;
using Pfc.Central.Contracts;
using Pfc.Central.Services;
using Pfc.Domain;

namespace Pfc.Central.Tests;

public sealed class ServiceEditStateTests
{
    private static ServicePayload Sample() => new()
    {
        Name = "Morning service",
        Date = new DateOnly(2027, 1, 3),
        StartTime = new TimeOnly(10, 0),
        Status = ServiceStatus.Ready,
        DefaultThemeId = Guid.NewGuid(),
        Notes = "A note",
        People = [new ServicePerson("Reader", "Person A"), new ServicePerson("Sound", "Person B")],
        Entries =
        [
            new ServiceEntry { Id = "a", Kind = ServiceEntryKind.Text, Title = "Welcome", Slides = ["Hello"] },
            new ServiceEntry { Id = "b", Kind = ServiceEntryKind.Song, SongId = Guid.NewGuid() },
            new ServiceEntry { Id = "c", Kind = ServiceEntryKind.Bible, TranslationId = "TST", Reference = "John 3:16" },
        ],
    };

    private static string Order(ServiceEditState state) => string.Concat(state.Entries.Select(e => e.Id));

    [Fact]
    public void A_payload_survives_the_round_trip()
    {
        ServicePayload original = Sample();
        ServicePayload back = ServiceEditState.From(original).ToPayload();
        Assert.Equal(
            CentralJson.ContentHash(ItemKinds.Service, original, null), CentralJson.ContentHash(ItemKinds.Service, back, null));
    }

    [Fact]
    public void Adding_moving_and_removing_keeps_entry_ids()
    {
        ServiceEditState state = ServiceEditState.From(Sample());
        state.Add(new ServiceEntry { Id = "d", Kind = ServiceEntryKind.Media });
        Assert.Equal("abcd", Order(state));
        state.Move("a", -1);
        state.Move("d", 1);
        state.Move("unknown", 1);
        Assert.Equal("abcd", Order(state));
        state.Move("a", 1);
        Assert.Equal("bacd", Order(state));
        state.MoveTo("d", "b");
        Assert.Equal("dbac", Order(state));
        state.MoveTo("d", "c");
        Assert.Equal("bacd", Order(state));
        state.Update("a", e => e with { Id = "changed", Note = "Softly" });
        Assert.Equal("Softly", state.Entries[1].Note);
        state.Remove("a");
        Assert.Equal("bcd", Order(state));
    }

    [Fact]
    public void A_snapshot_does_not_change_with_later_editing()
    {
        ServiceEditState state = ServiceEditState.From(Sample());
        ServicePayload snapshot = state.ToPayload();
        state.Remove("a");
        state.RemovePerson(0);
        Assert.Equal((3, 2), (snapshot.Entries.Count, snapshot.People.Count));
    }

    [Fact]
    public void People_can_be_added_changed_reordered_and_removed()
    {
        ServiceEditState state = ServiceEditState.From(Sample());
        state.AddPerson();
        state.UpdatePerson(2, role: "Host");
        state.UpdatePerson(2, name: "Person C");
        state.MovePerson(2, -1);
        state.MovePerson(0, -1);
        Assert.Equal(["Person A", "Person C", "Person B"], state.People.Select(p => p.Name));
        Assert.Equal("Host", state.People[1].Role);
        state.RemovePerson(0);
        state.RemovePerson(9);
        Assert.Equal(2, state.People.Count);
    }

    [Theory]
    [InlineData("2027-01-03", "2027-01-10")] // Source is a Sunday, today is that Sunday: a week later.
    [InlineData("2027-01-05", "2027-01-10")]
    [InlineData("2027-02-01", "2027-02-07")]
    public void A_duplicate_is_a_draft_on_the_next_same_weekday(string today, string expected)
    {
        ServicePayload source = Sample();
        ServicePayload copy = ServiceEditState.Duplicate(source, DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(expected, copy.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal((source.Name, ServiceStatus.Draft, source.StartTime, source.DefaultThemeId), (copy.Name, copy.Status, copy.StartTime, copy.DefaultThemeId));
        Assert.Equal(source.People, copy.People);
        Assert.Equal(source.Entries.Select(e => (e.Kind, e.Title, e.SongId, e.Reference)), copy.Entries.Select(e => (e.Kind, e.Title, e.SongId, e.Reference)));
        Assert.Empty(copy.Entries.Select(e => e.Id).Intersect(source.Entries.Select(e => e.Id)));
        Assert.Equal(3, copy.Entries.Select(e => e.Id).Distinct().Count());
    }
}

public sealed class ServiceTextTests
{
    [Theory]
    [InlineData("en", "Sun 2027-01-03", "John 3:16-21")]
    [InlineData("nl", "zo 2027-01-03", "Johannes 3:16-21")]
    [InlineData("de", "So 2027-01-03", "Johannes 3,16-21")]
    [InlineData("fr", "dim. 2027-01-03", "Jean 3:16-21")]
    public void Dates_and_references_are_in_the_language_of_the_person_and_can_be_typed_back(string language, string date, string reference)
    {
        var text = new UiText();
        text.Use(language);
        Assert.Equal(date, ServiceText.Date(new DateOnly(2027, 1, 3), text));
        Assert.Equal(reference, ServiceText.Reference("John 3:16-21", text));
        Assert.True(BibleReference.TryParse(reference, out BibleReference? again));
        Assert.Equal("John 3:16-21", again.ToString());
        Assert.Equal("nonsense", ServiceText.Reference("nonsense", text));
    }
}

public sealed class ServiceCheckerTests
{
    private static readonly DateOnly Today = new(2027, 1, 3);
    private static readonly Guid SongId = Guid.NewGuid();
    private static readonly Guid ImageId = Guid.NewGuid();
    private static readonly Guid VideoId = Guid.NewGuid();
    private static readonly Guid ThemeId = Guid.NewGuid();

    private static ServiceReferences References(SongPayload? song = null) => new()
    {
        Songs = new Dictionary<Guid, SongPayload> { [SongId] = song ?? CentralFactory.Song("Invented song") with { CcliNumber = "1" } },
        Themes = new Dictionary<Guid, ThemePayload> { [ThemeId] = new ThemePayload(Theme.Default) },
        Media = new Dictionary<Guid, MediaRef>
        {
            [ImageId] = new(ImageId, new MediaPayload { FileName = "picture.png", MediaType = "image" }, null),
            [VideoId] = new(VideoId, new MediaPayload { FileName = "clip.mp4", MediaType = "video" }, null),
        },
        Bibles = new Dictionary<string, BibleRef>(StringComparer.OrdinalIgnoreCase)
        {
            ["TST"] = new(Guid.NewGuid(), new BiblePayload("TST", "Test translation", "en", null, 1), null),
        },
    };

    private static IReadOnlyList<ServiceIssue> Check(ServiceReferences references, params ServiceEntry[] entries) =>
        ServiceChecker.Check(new ServicePayload { Name = "S", Date = Today, Entries = entries }, references, Today, new UiText());

    private static ServiceEntry Song(Guid id) => new() { Kind = ServiceEntryKind.Song, SongId = id };

    private static ServiceEntry Reading(string? translation, string reference) =>
        new() { Kind = ServiceEntryKind.Bible, TranslationId = translation, Reference = reference };

    private static ServiceEntry Media(Guid id) => new() { Kind = ServiceEntryKind.Media, MediaId = id };

    [Fact]
    public void A_complete_service_has_no_findings() => Assert.Empty(Check(
        References(), Song(SongId) with { ThemeId = ThemeId }, Reading("tst", "John 3:16-21"), Media(ImageId),
        new ServiceEntry { Kind = ServiceEntryKind.Text, Slides = ["Welcome"] }));

    [Fact]
    public void An_empty_service_is_a_problem() => Assert.Equal(IssueSeverity.Problem, Assert.Single(Check(References())).Severity);

    [Fact]
    public void Deleted_or_missing_items_are_problems()
    {
        ServiceEntry song = Song(Guid.NewGuid());
        ServiceEntry media = Media(Guid.NewGuid());
        ServiceEntry themed = Song(SongId) with { ThemeId = Guid.NewGuid() };
        IReadOnlyList<ServiceIssue> issues = Check(References(), song, media, themed);
        Assert.Equal([song.Id, media.Id, themed.Id], issues.Select(i => i.EntryId));
        Assert.All(issues, i => Assert.Equal(IssueSeverity.Problem, i.Severity));
        Assert.StartsWith("Item 1 (Missing song)", issues[0].Message, StringComparison.Ordinal);

        var service = new ServicePayload { Name = "S", Date = Today, DefaultThemeId = Guid.NewGuid(), Entries = [Song(SongId)] };
        Assert.Contains("default theme", Assert.Single(ServiceChecker.Check(service, References(), Today, new UiText())).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("XYZ", "John 3:16", "not on the server")]
    [InlineData(null, "John 3:16", "not on the server")]
    [InlineData("TST", "not a reference", "cannot be read")]
    public void A_reading_needs_a_translation_and_a_reference(string? translation, string reference, string expected)
    {
        ServiceIssue issue = Assert.Single(Check(References(), Reading(translation, reference)));
        Assert.Equal(IssueSeverity.Problem, issue.Severity);
        Assert.Contains(expected, issue.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("123", null, false)]
    [InlineData(null, "Public domain", false)]
    public void A_song_without_number_and_copyright_is_a_warning(string? ccli, string? copyright, bool warns)
    {
        SongPayload song = CentralFactory.Song("Invented song") with { CcliNumber = ccli, Copyright = copyright };
        IReadOnlyList<ServiceIssue> issues = Check(References(song), Song(SongId));
        Assert.Equal(warns ? [IssueSeverity.Warning] : [], issues.Select(i => i.Severity));
    }

    [Fact]
    public void A_vanished_arrangement_is_a_warning() => Assert.Equal(
        IssueSeverity.Warning, Assert.Single(Check(References(), Song(SongId) with { Arrangement = "Gone" })).Severity);

    [Fact]
    public void Media_other_than_images_is_a_problem() =>
        Assert.Contains("not an image", Assert.Single(Check(References(), Media(VideoId))).Message, StringComparison.Ordinal);

    [Fact]
    public void A_past_date_is_only_information()
    {
        var service = new ServicePayload { Name = "S", Date = Today.AddDays(-1), Entries = [Song(SongId)] };
        Assert.Equal(IssueSeverity.Info, Assert.Single(ServiceChecker.Check(service, References(), Today, new UiText())).Severity);
    }

    [Theory]
    [InlineData("#FF8000", "rgba(255,128,0,1)")]
    [InlineData("#80FF8000", "rgba(255,128,0,0.502)")]
    [InlineData("red", null)]
    [InlineData("#FFF", null)]
    [InlineData("#000000;background-image:url(x)", null)]
    [InlineData("#000000\n", null)]
    public void Only_hex_colours_reach_a_style(string value, string? expected) => Assert.Equal(expected, ThemeCss.Color(value));

    [Fact]
    public void A_preview_ignores_a_background_that_is_no_hash() =>
        Assert.DoesNotContain("url(", ThemeCss.Preview(Theme.Default with { BackgroundColor = "x'" }, "');x:url('"), StringComparison.Ordinal);
}

public sealed class ServiceEditSessionTests
{
    private static ServicePayload New(string name = "Morning service") => new() { Name = name, Date = new DateOnly(2027, 1, 10) };

    private static async Task<(Guid Id, ServiceEditSession Session)> OpenAsync(CentralFactory server, TimeSpan? debounce = null)
    {
        LibraryStore store = server.Get<LibraryStore>();
        Guid id = (await store.UpsertAsync(ItemKinds.Service, null, New(), null, "first@example.org")).Item!.Id;
        var session = new ServiceEditSession(store, id, "editor@example.org", new UiText(), debounce);
        await session.LoadAsync();
        return (id, session);
    }

    private static async Task<ServicePayload> StoredAsync(CentralFactory server, Guid id) =>
        (await server.Get<LibraryStore>().GetAsync(id))!.Payload<ServicePayload>()!;

    [Fact]
    public async Task Changes_are_saved_and_typing_is_collected()
    {
        await using var server = new CentralFactory();
        (Guid id, ServiceEditSession session) = await OpenAsync(server, TimeSpan.FromMilliseconds(150));
        using ServiceEditSession _ = session;
        await session.ChangeAsync(s => s.AddPerson("Reader", "Person A"));
        Assert.Equal(SaveState.Saved, session.Save);
        long before = session.Revision;

        Task first = session.ChangeAsync(s => s.Notes = "a", immediate: false);
        Task second = session.ChangeAsync(s => s.Notes = "ab", immediate: false);
        await Task.WhenAll(first, second);
        ServicePayload stored = await StoredAsync(server, id);
        Assert.Equal(("ab", "Person A"), (stored.Notes, stored.People.Single().Name));
        Assert.Equal(before + 1, session.Revision);
        Assert.Equal("editor@example.org", (await server.Get<LibraryStore>().GetAsync(id))!.UpdatedBy);
    }

    [Fact]
    public async Task A_change_by_someone_else_is_not_overwritten()
    {
        await using var server = new CentralFactory();
        (Guid id, ServiceEditSession session) = await OpenAsync(server);
        using ServiceEditSession _ = session;
        await server.Get<LibraryStore>().UpsertAsync(ItemKinds.Service, id, New("Theirs"), null, "other@example.org");

        await session.ChangeAsync(s => s.Name = "Mine");
        Assert.Equal("Theirs", (await StoredAsync(server, id)).Name);
        Assert.Equal("Theirs", session.State.Name);
        Assert.Contains("Changed by other@example.org; you now see the newest version", session.Notice, StringComparison.Ordinal);
        Assert.False(session.Dirty);

        await session.ChangeAsync(s => s.Name = "Mine, again");
        Assert.Equal("Mine, again", (await StoredAsync(server, id)).Name);
    }

    [Fact]
    public async Task Without_an_unsaved_change_the_page_follows_quietly_and_a_deleted_service_stays_deleted()
    {
        await using var server = new CentralFactory();
        (Guid id, ServiceEditSession session) = await OpenAsync(server);
        using ServiceEditSession _ = session;
        LibraryStore store = server.Get<LibraryStore>();
        UpsertResult theirs = await store.UpsertAsync(ItemKinds.Service, id, New("Theirs"), null, "other@example.org");
        await session.OnLibraryChangedAsync(new LibraryChangedEventArgs(id, ItemKinds.Service, theirs.Item!.Revision, false));
        Assert.Equal(("Theirs", null), (session.State.Name, session.Notice));

        await store.DeleteAsync(id, "other@example.org");
        await session.ChangeAsync(s => s.Name = "Back again");
        Assert.False(session.Exists);
        Assert.True((await store.GetAsync(id))!.Deleted);
        Assert.Contains("deleted", session.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Text_typed_while_a_change_from_elsewhere_is_read_is_not_dropped()
    {
        await using var server = new CentralFactory();
        LibraryStore store = server.Get<LibraryStore>();
        Guid id = (await store.UpsertAsync(ItemKinds.Service, null, New(), null, "first@example.org")).Item!.Id;
        ServiceEditSession? session = null;
        Task typing = Task.CompletedTask;
        using var opened = session = new ServiceEditSession(store, id, "editor@example.org", new UiText(), TimeSpan.FromMilliseconds(300), () =>
        {
            typing = session!.ChangeAsync(s => s.Notes = "typed", immediate: false);
            return Task.CompletedTask;
        });
        await session.LoadAsync();
        UpsertResult theirs = await store.UpsertAsync(ItemKinds.Service, id, New("Theirs"), null, "other@example.org");

        await session.OnLibraryChangedAsync(new LibraryChangedEventArgs(id, ItemKinds.Service, theirs.Item!.Revision, false));
        Assert.Equal("typed", session.State.Notes);

        await typing;
        Assert.Contains("Your last change was not saved", session.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_conflict_notice_stays_until_it_is_dismissed()
    {
        await using var server = new CentralFactory();
        (Guid id, ServiceEditSession session) = await OpenAsync(server, TimeSpan.FromMilliseconds(10));
        using ServiceEditSession _ = session;
        await server.Get<LibraryStore>().UpsertAsync(ItemKinds.Service, id, New("Theirs"), null, "other@example.org");
        await session.ChangeAsync(s => s.Name = "Mine");

        await session.ChangeAsync(s => s.Notes = "a", immediate: false);
        await session.ChangeAsync(s => s.Name = "Mine, again");
        Assert.Contains("Changed by other@example.org", session.Notice, StringComparison.Ordinal);
        session.DismissNotice();
        Assert.Null(session.Notice);
    }

    [Fact]
    public async Task A_refused_change_says_why()
    {
        await using var server = new CentralFactory();
        (Guid _, ServiceEditSession session) = await OpenAsync(server);
        using ServiceEditSession disposed = session;
        await session.ChangeAsync(s => s.Name = " ");
        Assert.Equal(SaveState.Failed, session.Save);
        Assert.Contains("needs a name", session.SaveError, StringComparison.Ordinal);
    }
}

public sealed class ServicePageTests
{
    private static async Task<HttpClient> AdminAsync(CentralFactory server)
    {
        HttpClient browser = server.Browser();
        using HttpResponseMessage response = await CentralFactory.SignInAsync(browser);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return browser;
    }

    private static async Task<Guid> SeedAsync(CentralFactory server)
    {
        LibraryStore store = server.Get<LibraryStore>();
        string bible = await server.StoreBlobAsync(Encoding.UTF8.GetBytes(
            "<XMLBIBLE biblename=\"Test\"><BIBLEBOOK bnumber=\"43\"><CHAPTER cnumber=\"3\"><VERS vnumber=\"16\">Verse text 1</VERS></CHAPTER></BIBLEBOOK></XMLBIBLE>"));
        await store.UpsertAsync(ItemKinds.Bible, null, new BiblePayload("TST", "Test translation", "en", null, 1), bible, "test");
        Guid song = (await store.UpsertAsync(ItemKinds.Song, null,
            CentralFactory.Song("Invented song", "First line of an invented song") with { Authors = ["An Author"] }, null, "test")).Item!.Id;
        var service = new ServicePayload
        {
            Name = "Morning service",
            Date = new DateOnly(2027, 1, 10),
            Entries =
            [
                new ServiceEntry { Kind = ServiceEntryKind.Song, SongId = song },
                new ServiceEntry { Kind = ServiceEntryKind.Bible, TranslationId = "TST", Reference = "John 3:16" },
                new ServiceEntry { Kind = ServiceEntryKind.Text, Title = "Announcements", Slides = ["Coffee"] },
            ],
        };
        return (await store.UpsertAsync(ItemKinds.Service, null, service, null, "test")).Item!.Id;
    }

    [Fact]
    public async Task The_list_and_every_tab_render_for_an_admin()
    {
        await using var server = new CentralFactory();
        Guid id = await SeedAsync(server);
        HttpClient browser = await AdminAsync(server);

        string list = await browser.GetStringAsync("/services");
        Assert.Contains("Morning service", list, StringComparison.Ordinal);
        Assert.Contains("3 items", list, StringComparison.Ordinal);
        Assert.Contains("1 warning<", list, StringComparison.Ordinal);
        Assert.Contains("New service", list, StringComparison.Ordinal);

        (string Tab, string Expected)[] tabs =
        [
            ("order", "Announcements"), ("songs", "First line of an invented song"), ("readings", "Verse text 1"),
            ("look", "Default theme of this service"), ("media", "No media in this service."),
            ("people", "Notes for the team"), ("check", "An Author"),
        ];
        foreach ((string tab, string expected) in tabs)
        {
            string page = await browser.GetStringAsync($"/services/{id}?tab={tab}");
            Assert.Contains("Morning service", page, StringComparison.Ordinal);
            Assert.Contains(expected, page, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_viewer_reads_without_edit_controls()
    {
        await using var server = new CentralFactory();
        Guid id = await SeedAsync(server);
        await server.Get<UserService>().CreateAsync("viewer@example.org", "Viewer", "long-enough-password", Persistence.UserRoles.Viewer, "test");
        HttpClient browser = server.Browser();
        using HttpResponseMessage signedIn = await CentralFactory.SignInAsync(browser, "viewer@example.org", "long-enough-password");

        string page = await browser.GetStringAsync($"/services/{id}");
        Assert.Contains("Announcements", page, StringComparison.Ordinal);
        foreach (string control in new[] { "+ Song", "Duplicate", ">Delete<", "Note for the operator" })
        {
            Assert.DoesNotContain(control, page, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("New service", await browser.GetStringAsync("/services"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_planner_without_library_rights_picks_media_but_cannot_upload()
    {
        await using var server = new CentralFactory();
        Guid id = await SeedAsync(server);
        await server.Get<UserService>().CreateAsync(
            "planner@example.org", "Planner", "long-enough-password", Persistence.UserRoles.ServicePlanner, "test");
        HttpClient browser = server.Browser();
        using HttpResponseMessage signedIn = await CentralFactory.SignInAsync(browser, "planner@example.org", "long-enough-password");

        string page = await browser.GetStringAsync($"/services/{id}?tab=media");
        Assert.True(page.Contains("Media from the library", StringComparison.Ordinal), page);
        Assert.DoesNotContain("type=\"file\"", page, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/services")]
    [InlineData("/services/6f9619ff-8b86-d011-b42d-00c04fc964ff")]
    public async Task Anonymous_visitors_are_sent_to_sign_in(string url)
    {
        await using var server = new CentralFactory();
        using HttpResponseMessage response = await server.Browser().GetAsync(url);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/login", response.Headers.Location!.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_service_says_so()
    {
        await using var server = new CentralFactory();
        HttpClient browser = await AdminAsync(server);
        Assert.Contains("Service not found", await browser.GetStringAsync($"/services/{Guid.NewGuid()}"), StringComparison.Ordinal);
    }
}
