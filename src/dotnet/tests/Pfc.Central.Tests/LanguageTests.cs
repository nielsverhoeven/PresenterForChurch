// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Pfc.Bibles;
using Pfc.Central.Contracts;
using Pfc.Central.Persistence;
using Pfc.Central.Resources;
using Pfc.Central.Services;
using Pfc.Domain;

namespace Pfc.Central.Tests;

public sealed partial class LanguageTests
{
    private const string SignInDutch = "<h1>Aanmelden</h1>";

    public static TheoryData<string> AllProviders => Providers.All;

    private static async Task ChooseAsync(HttpClient browser, string page, string language)
    {
        using HttpResponseMessage chosen = await CentralFactory.SubmitAsync(
            browser, page, "/account/language", new() { ["language"] = language, ["returnUrl"] = page });
        Assert.Equal(HttpStatusCode.Redirect, chosen.StatusCode);
        Assert.Equal(page, chosen.Headers.Location!.OriginalString);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task The_administrator_sets_the_preferred_language_and_a_person_can_choose_another(string provider)
    {
        await using var server = new CentralFactory(provider);
        await server.Get<UserService>().CreateAsync("reader@example.org", "Reader", CentralFactory.AdminPassword, UserRoles.Viewer, "test");
        HttpClient admin = server.Browser();
        HttpClient reader = server.Browser();
        (await CentralFactory.SignInAsync(admin)).Dispose();
        (await CentralFactory.SignInAsync(reader, "reader@example.org")).Dispose();
        Assert.Contains("<h1>Overview</h1>", await reader.GetStringAsync("/"), StringComparison.Ordinal);

        using (HttpResponseMessage set = await CentralFactory.SubmitAsync(admin, "/settings", "/settings/language", new() { ["language"] = "nl" }))
        {
            Assert.Equal("/settings?changed=1", set.Headers.Location!.OriginalString);
        }

        // Everybody without a choice of their own follows, also before signing in.
        string overview = await reader.GetStringAsync("/");
        Assert.Contains("<html lang=\"nl\">", overview, StringComparison.Ordinal);
        Assert.Contains("<h1>Overzicht</h1>", overview, StringComparison.Ordinal);
        Assert.Contains(SignInDutch, await server.Browser().GetStringAsync("/login"), StringComparison.Ordinal);
        Assert.Contains("gewijzigd (instellingen)", await admin.GetStringAsync("/"), StringComparison.Ordinal);

        await ChooseAsync(reader, "/account", "de");
        Assert.Contains("<html lang=\"de\">", await reader.GetStringAsync("/"), StringComparison.Ordinal);
        Assert.Contains("<html lang=\"nl\">", await admin.GetStringAsync("/"), StringComparison.Ordinal);

        // The choice is on the account, so it is there in another browser too, and stays when the church changes its language.
        HttpClient elsewhere = server.Browser();
        (await CentralFactory.SignInAsync(elsewhere, "reader@example.org")).Dispose();
        await server.Get<LanguageService>().SetPreferredAsync("fr", "test");
        Assert.Contains("<html lang=\"de\">", await elsewhere.GetStringAsync("/"), StringComparison.Ordinal);

        await ChooseAsync(reader, "/account", string.Empty);
        Assert.Contains("<html lang=\"fr\">", await reader.GetStringAsync("/"), StringComparison.Ordinal);
        Assert.Contains("<html lang=\"fr\">", await reader.GetStringAsync("/login"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/account/language", "/account")]
    [InlineData("/account/password", "/account")]
    [InlineData("/settings/language", "/settings")]
    public async Task Signing_in_again_after_a_form_was_open_too_long_ends_at_the_page_of_that_form(string form, string page)
    {
        await using var server = new CentralFactory();
        using HttpResponseMessage response = await server.Browser().GetAsync(form);
        Assert.Equal(page, response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task The_sign_in_page_can_be_read_in_another_language_without_an_account()
    {
        await using var server = new CentralFactory();
        HttpClient browser = server.Browser();
        await ChooseAsync(browser, "/login", "nl");
        Assert.Contains(SignInDutch, await browser.GetStringAsync("/login"), StringComparison.Ordinal);
        Assert.Contains("niet gelukt", await browser.GetStringAsync("/login?error=1"), StringComparison.Ordinal);
        Assert.Contains("name=\"returnUrl\" value=\"/login?ReturnUrl=%2Fsongs&amp;local=1\"",
            await browser.GetStringAsync("/login?ReturnUrl=/songs&local=1"), StringComparison.Ordinal);
        Assert.Equal("en", await server.Get<LanguageService>().GetPreferredAsync());

        // The choice of this browser does not touch the account that signs in here.
        (await CentralFactory.SignInAsync(browser)).Dispose();
        Assert.Contains("<html lang=\"en\">", await browser.GetStringAsync("/"), StringComparison.Ordinal);

        // An unknown language and a return address elsewhere are not taken over.
        using HttpResponseMessage odd = await CentralFactory.SubmitAsync(
            server.Browser(), "/login", "/account/language", new() { ["language"] = "xx", ["returnUrl"] = "//example.org" });
        Assert.Equal("/", odd.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Only_an_administrator_changes_the_preferred_language()
    {
        await using var server = new CentralFactory();
        await server.Get<UserService>().CreateAsync(
            "editor@example.org", "Editor", CentralFactory.AdminPassword, UserRoles.LibraryEditor | UserRoles.ServicePlanner, "test");
        HttpClient browser = server.Browser();
        (await CentralFactory.SignInAsync(browser, "editor@example.org")).Dispose();
        using HttpResponseMessage refused = await CentralFactory.SubmitAsync(browser, "/account", "/settings/language", new() { ["language"] = "nl" });
        Assert.NotEqual("/settings?changed=1", refused.Headers.Location?.OriginalString);
        Assert.Equal("en", await server.Get<LanguageService>().GetPreferredAsync());
        await Assert.ThrowsAsync<CentralException>(() => server.Get<LanguageService>().SetPreferredAsync("xx", "test"));
    }

    [Fact]
    public async Task The_first_administrator_chooses_the_language_of_the_church()
    {
        await using var server = new CentralFactory(settings: new() { ["Central:Bootstrap:AdminEmail"] = null, ["Central:Bootstrap:AdminPassword"] = null });
        HttpClient browser = server.Browser();
        string code = server.Log.Select(l => SetupCode().Match(l)).First(m => m.Success).Value;
        using (HttpResponseMessage made = await CentralFactory.SubmitAsync(browser, "/setup", "/account/setup", new()
        {
            ["code"] = code, ["email"] = "first@example.org", ["displayName"] = "First", ["password"] = CentralFactory.AdminPassword, ["language"] = "nl",
        }))
        {
            Assert.Equal("/", made.Headers.Location!.OriginalString);
        }

        Assert.Contains("<h1>Overzicht</h1>", await browser.GetStringAsync("/"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_device_is_told_the_preferred_language()
    {
        await using var server = new CentralFactory();
        (HttpClient device, _) = await server.DeviceAsync();
        await server.Get<LanguageService>().SetPreferredAsync("de", "test");
        ServerInfo info = (await device.GetFromJsonAsync<ServerInfo>(SyncProtocol.BasePath + "/info", CentralJson.Options))!;
        Assert.Equal("de", info.Language);

        // The API itself stays English: its texts are for logs and other programs.
        using HttpResponseMessage error = await device.GetAsync(SyncProtocol.BasePath + "/changes?since=x");
        Assert.Contains("is a number", await error.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_refusal_is_shown_in_the_language_of_the_person_and_logged_in_English()
    {
        CentralException refusal = CentralException.Refused(ErrorCodes.BadRequest, "Errors.PasswordLength", 12, 256);
        var text = new UiText();
        text.Use("nl");
        Assert.Equal("A password has at least 12 and at most 256 characters.", refusal.Message);
        Assert.Equal("Een wachtwoord heeft minstens 12 en hoogstens 256 tekens.", text.Of(refusal));
        Assert.Equal("Plain.", text.Of(new CentralException("Plain.")));
    }

    [Fact]
    public void Every_table_has_every_text_in_every_language()
    {
        var problems = new List<string>();
        var owner = new HashSet<string>();
        foreach (string area in UiStrings.Areas)
        {
            IReadOnlyDictionary<string, string> english = UiStrings.Table(area, UiLanguages.Default);
            problems.AddRange(english.Keys.Where(k => !k.StartsWith(area + ".", StringComparison.Ordinal) || !owner.Add(k)).Select(k => $"{k} does not belong in {area}"));
            foreach (UiLanguage language in UiLanguages.All)
            {
                IReadOnlyDictionary<string, string> other = UiStrings.Table(area, language.Code);
                problems.AddRange(english.Keys.Except(other.Keys).Select(k => $"{language.Code} lacks {k}"));
                problems.AddRange(other.Keys.Except(english.Keys).Select(k => $"only {language.Code} has {k}"));
                problems.AddRange(other.Where(t => string.IsNullOrWhiteSpace(t.Value) || (english.TryGetValue(t.Key, out string? e) && Placeholders(e) != Placeholders(t.Value)))
                    .Select(t => $"{language.Code} {t.Key}: {t.Value}"));
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Every_text_the_code_asks_for_exists()
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Join(root, "Pfc.Central", "Pfc.Central.csproj")))
        {
            root = Path.GetDirectoryName(root);
        }

        var known = UiStrings.Areas.SelectMany(a => UiStrings.Table(a, UiLanguages.Default).Keys).ToHashSet();
        string[] used = [.. Directory.EnumerateFiles(Path.Join(root!, "Pfc.Central"), "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => Key().Matches(File.ReadAllText(f))).Select(m => m.Groups[1].Value).Distinct()];
        Assert.True(used.Length > 100);
        string[] missing = [.. used.Where(k => !known.Contains(k) && !known.Contains(k + ".One"))];
        Assert.True(missing.Length == 0, string.Join(", ", missing));
    }

    private static string Placeholders(string s) => string.Join(',', Placeholder().Matches(s).Select(m => m.Value).Distinct().Order(StringComparer.Ordinal));

    private static readonly string[] MediaTypes = ["image", "video", "audio", "other", "missing"];

    private static readonly string[] ServiceTabs = ["order", "songs", "readings", "look", "media", "people", "check"];

    [Fact]
    public void Keys_that_are_put_together_from_a_value_exist_for_every_value()
    {
        string[] keys =
        [
            .. Enum.GetNames<SectionKind>().Select(k => "Songs.Kind." + k),
            .. Enum.GetNames<ServiceEntryKind>().Select(k => "Services.Kind." + k),
            .. Enum.GetNames<ServiceStatus>().Select(k => "Services.Status." + k),
            .. Enum.GetNames<IssueSeverity>().Select(k => "Services.Severity." + k),
            .. Enum.GetNames<DayOfWeek>().Select(k => "Common.Day." + k),
            .. MediaTypes.Select(k => "Common.MediaType." + k),
            .. ServiceTabs.Select(k => "Services.Tab." + k),
        ];
        Assert.DoesNotContain(keys, k => UiStrings.Get(k, "en") == k);
    }

    [Theory]
    [InlineData("nl")]
    [InlineData("de")]
    [InlineData("fr")]
    public void The_catalogue_of_free_Bibles_is_translated(string language)
    {
        var text = new UiText();
        text.Use(language);
        foreach (BibleCatalogEntry entry in BibleCatalog.Default.Translations)
        {
            // Names of languages can be the same in two languages; then the key must still be there.
            Assert.NotEqual("Bibles.Language." + entry.Language, text["Bibles.Language." + entry.Language]);
            Assert.NotEqual(entry.Scope, BibleTexts.Scope(entry, text));
            Assert.True(entry.Note is null || BibleTexts.Note(entry, text) != entry.Note, entry.Id);

            // The English table is a copy: a correction in the catalogue must reach it.
            Assert.Equal(entry.LanguageName, BibleTexts.Language(entry, new UiText()));
            Assert.Equal(entry.Note, BibleTexts.Note(entry, new UiText()));
        }

        BibleDownloadError[] elsewhere = [BibleDownloadError.Unknown, BibleDownloadError.Network, BibleDownloadError.Storage];
        Assert.DoesNotContain(Enum.GetValues<BibleDownloadError>().Except(elsewhere), e => BibleTexts.ErrorKey(e) is null);
    }

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex Placeholder();

    // A whole key in quotes; "Admin.Kind." + kind and the like end with a dot and are not keys.
    [GeneratedRegex(@"""((?:Common|Account|Admin|Errors|Songs|SongSelect|Bibles|Media|Services|Themes)\.[A-Za-z][A-Za-z0-9_.-]*[A-Za-z0-9])""")]
    private static partial Regex Key();

    [GeneratedRegex("[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}")]
    private static partial Regex SetupCode();
}
