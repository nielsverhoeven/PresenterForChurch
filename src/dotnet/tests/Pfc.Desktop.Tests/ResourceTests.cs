// SPDX-License-Identifier: GPL-3.0-only
using System.Text.RegularExpressions;
using Pfc.Desktop.Resources;
using Pfc.Domain;

namespace Pfc.Desktop.Tests;

public partial class ResourceTests
{
    private static string DesktopDir()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Join(dir, "Pfc.Desktop", "Pfc.Desktop.csproj")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        return Path.Join(dir ?? throw new InvalidOperationException("src/dotnet not found"), "Pfc.Desktop");
    }

    /// <summary>
    /// An item that was loaded into an editor is saved through <c>Pfc.Sync.LocalEdits</c>, so that a sync that changed it
    /// meanwhile is never overwritten. Only a new item may be written straight to the library; this lists those places.
    /// </summary>
    [Fact]
    public void Only_new_items_are_saved_without_the_guard_of_the_sync()
    {
        string[] allowed =
        [
            "ThemesViewModel.cs: await _db.Themes.SaveAsync(copy)", // "New theme": a copy with id 0
            "ServiceWorkspace.cs: await _db.Services.SaveAsync(new Service { Name = name.Trim() }, ct)",
            "ServiceWorkspace.cs: await _db.Services.SaveAsync(new Service { Name = name.Trim(), Date = date }, ct)",
            "ServiceWorkspace.cs: await _db.Services.SaveAsync(new Service { Name = newServiceName.Trim() }, ct)",
        ];
        var found = new List<string>();
        foreach (string file in Directory.EnumerateFiles(DesktopDir(), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                File.ReadAllText(file), @"await \w+(\.\w+)*\.(Songs|Themes|Services)\.SaveAsync\((?:[^()]|\([^()]*\))*\)"))
            {
                found.Add(Path.GetFileName(file) + ": " + m.Value);
            }
        }

        Assert.Equal(allowed.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
    }

    /// <summary>Every UI language except English.</summary>
    public static TheoryData<string> Translations => new(UiLanguages.All.Select(l => l.Code).Where(c => c != UiLanguages.Default));

    [Theory]
    [MemberData(nameof(Translations))]
    public void Every_language_has_the_keys_of_English(string language)
    {
        var en = Loc.Table("en").Keys.ToHashSet();
        var other = Loc.Table(language).Keys.ToHashSet();
        Assert.NotEmpty(en);
        Assert.True(!en.Except(other).Any(), $"Missing in {language}: " + string.Join(", ", en.Except(other)));
        Assert.True(!other.Except(en).Any(), "Missing in en: " + string.Join(", ", other.Except(en)));
    }

    [Theory]
    [MemberData(nameof(Translations))]
    public void No_value_is_empty_and_placeholders_match(string language)
    {
        foreach ((string key, string en) in Loc.Table("en"))
        {
            string other = Loc.Get(key, language);
            Assert.False(string.IsNullOrWhiteSpace(en), key);
            Assert.False(string.IsNullOrWhiteSpace(other), key);
            Assert.True(Placeholders(en) == Placeholders(other), $"{language} {key}: {other}");
        }
    }

    /// <summary>Every table (the general one and one per area) in every language.</summary>
    public static TheoryData<string, string> TablesAndLanguages
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (string table in Loc.TableNames)
            {
                foreach (UiLanguage language in UiLanguages.All)
                {
                    data.Add(table, language.Code);
                }
            }

            return data;
        }
    }

    [Fact]
    public void There_is_a_table_for_every_area_of_the_window()
    {
        Assert.Equal(["Shell", "Sources", "Slides", "Live", "Settings", "Edit", "Bible"], Loc.Areas);
        Assert.Equal(1 + Loc.Areas.Count, Loc.TableNames.Count);
        foreach (string area in Loc.Areas)
        {
            foreach (UiLanguage language in UiLanguages.All)
            {
                string file = area + (language.Code == UiLanguages.Default ? string.Empty : "." + language.Code) + ".resx";
                Assert.True(File.Exists(Path.Join(DesktopDir(), "Resources", "Areas", file)), "Missing file: Resources/Areas/" + file);
            }
        }
    }

    [Theory]
    [MemberData(nameof(TablesAndLanguages))]
    public void Every_table_has_the_keys_of_its_English_table_and_no_empty_value(string table, string language)
    {
        IReadOnlyDictionary<string, string> en = Loc.Table(table, UiLanguages.Default);
        IReadOnlyDictionary<string, string> other = Loc.Table(table, language);
        Assert.True(!en.Keys.Except(other.Keys).Any(), $"Missing in {table} ({language}): " + string.Join(", ", en.Keys.Except(other.Keys)));
        Assert.True(!other.Keys.Except(en.Keys).Any(), $"Only in {table} ({language}): " + string.Join(", ", other.Keys.Except(en.Keys)));
        foreach ((string key, string value) in other)
        {
            Assert.False(string.IsNullOrWhiteSpace(value), $"{table} ({language}) {key}");
            Assert.True(Placeholders(en[key]) == Placeholders(value), $"{table} ({language}) {key}: {value}");
        }
    }

    [Fact]
    public void A_key_is_in_one_table_only_and_area_keys_start_with_the_area()
    {
        var owner = new Dictionary<string, string>();
        var problems = new List<string>();
        foreach (string table in Loc.TableNames)
        {
            foreach (string key in Loc.Table(table, UiLanguages.Default).Keys)
            {
                if (!owner.TryAdd(key, table))
                {
                    problems.Add($"{key} is in {owner[key]} and in {table}");
                }

                if (table != Loc.GeneralTable && !key.StartsWith(table["Areas.".Length..] + ".", StringComparison.Ordinal))
                {
                    problems.Add($"{key} in {table} does not start with the name of the area");
                }
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        // The merged view that the application uses holds every key of every table.
        Assert.Equal(owner.Count, Loc.Table(UiLanguages.Default).Count);
    }

    [Theory]
    [InlineData("Shell.Workspace.Show", "Show", "Presenteren", "Präsentieren", "Présenter")]
    [InlineData("Live.Key.Take", "Ctrl+Enter", "Ctrl+Enter", "Ctrl+Enter", "Ctrl+Entrée")]
    public void Strings_of_an_area_table_are_found_in_every_language(string key, string en, string nl, string de, string fr)
    {
        Assert.Equal(en, Loc.Get(key, "en"));
        Assert.Equal(nl, Loc.Get(key, "nl"));
        Assert.Equal(de, Loc.Get(key, "de"));
        Assert.Equal(fr, Loc.Get(key, "fr"));
        Assert.Equal(en, Loc.Get(key, "xx"));
    }

    /// <summary>Within one menu no two items share an access key (the letter after the underscore), in any language.</summary>
    [Fact]
    public void Access_keys_are_unique_within_a_menu()
    {
        var problems = new List<string>();
        System.Xml.Linq.XNamespace av = "https://github.com/avaloniaui";
        foreach (string file in Directory.EnumerateFiles(DesktopDir(), "*.axaml", SearchOption.AllDirectories))
        {
            System.Xml.Linq.XDocument doc = System.Xml.Linq.XDocument.Load(file);
            foreach (System.Xml.Linq.XElement menu in doc.Descendants().Where(e => e.Name == av + "Menu" || e.Name == av + "MenuItem" || e.Name == av + "MenuFlyout" || e.Name == av + "ContextMenu"))
            {
                string[] keys = [.. menu.Elements(av + "MenuItem").Select(i => XamlKey().Match((string?)i.Attribute("Header") ?? string.Empty)).Where(m => m.Success).Select(m => m.Groups[1].Value)];
                foreach (UiLanguage language in UiLanguages.All)
                {
                    foreach (IGrouping<char, string> clash in keys.Where(k => Loc.Get(k, language.Code).Contains('_'))
                                 .GroupBy(k => char.ToUpperInvariant(Loc.Get(k, language.Code)[Loc.Get(k, language.Code).IndexOf('_') + 1])).Where(g => g.Count() > 1))
                    {
                        problems.Add($"{Path.GetFileName(file)} ({language.Code}): {string.Join(", ", clash)} share access key {clash.Key}");
                    }
                }
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void The_language_choice_lists_every_language_and_unknown_codes_become_English()
    {
        Assert.Equal(["Preferred language of the church", "English", "Nederlands", "Deutsch", "Français"], Pfc.Desktop.ViewModels.Options.Languages().Select(o => o.Name));
        Assert.Equal("en", UiLanguages.Normalize("xx"));
        Assert.Equal("en", UiLanguages.Normalize(null));
        Assert.Equal("fr", UiLanguages.Normalize("fr"));
    }

    [Fact]
    public void Every_key_used_in_xaml_and_code_exists()
    {
        var keys = Loc.Table("en").Keys.ToHashSet();
        var used = new HashSet<string>();
        foreach (string file in Directory.EnumerateFiles(DesktopDir(), "*.axaml", SearchOption.AllDirectories))
        {
            foreach (Match m in XamlKey().Matches(File.ReadAllText(file)))
            {
                used.Add(m.Groups[1].Value);
            }
        }

        foreach (string file in Directory.EnumerateFiles(DesktopDir(), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains("/obj/", StringComparison.Ordinal) && !f.Contains("/bin/", StringComparison.Ordinal)))
        {
            foreach (Match m in CodeKey().Matches(File.ReadAllText(file)))
            {
                used.Add(m.Groups[1].Value);
            }
        }

        Assert.NotEmpty(used);
        string[] missing = used.Where(k => !k.EndsWith('.') && !keys.Contains(k)).ToArray();
        Assert.True(missing.Length == 0, "Missing keys: " + string.Join(", ", missing));
    }

    /// <summary>B08 AC4: no hard-coded user-visible text in XAML. Key hints (F1, Ctrl+F) and S/M/L are not words.</summary>
    [Fact]
    public void Xaml_has_no_hard_coded_visible_strings()
    {
        var offenders = new List<string>();
        Regex attr = VisibleAttribute();
        foreach (string file in Directory.EnumerateFiles(DesktopDir(), "*.axaml", SearchOption.AllDirectories))
        {
            foreach (Match m in attr.Matches(File.ReadAllText(file)))
            {
                string value = m.Groups[2].Value;
                if (value.StartsWith('{') || Allowed().IsMatch(value))
                {
                    continue;
                }

                offenders.Add($"{Path.GetFileName(file)}: {m.Groups[1].Value}=\"{value}\"");
            }
        }

        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void Church_terms_follow_the_glossary()
    {
        Assert.Equal("Leeg", Loc.Get("Top.Blank", "nl"));
        Assert.Equal("Alles wissen", Loc.Get("Top.ClearAll", "nl"));
        Assert.Equal("Refrein", Loc.Get("Section.Chorus", "nl"));
        Assert.Equal("Couplet", Loc.Get("Section.Verse", "nl"));
        Assert.Equal("Brug", Loc.Get("Section.Bridge", "nl"));
        Assert.Equal("Bijbel", Loc.Get("Shell.Workspace.Bible", "nl"));
        Assert.Equal("Thema's", Loc.Get("Screen.Themes", "nl"));
        Assert.Equal("Uitvoer", Loc.Get("Screen.Outputs", "nl"));
        Assert.Equal("Strophe", Loc.Get("Section.Verse", "de"));
        Assert.Equal("Couplet", Loc.Get("Section.Verse", "fr"));
        Assert.Equal("Blank", Loc.Get("Top.Blank", "en"));
        Assert.Equal("Clear", Loc.Get("Prompt.Clear", "en"));
    }

    [Fact]
    public void One_slide_is_not_written_as_a_plural()
    {
        Assert.Equal("1 slide", Pfc.Desktop.ViewModels.Options.SlideCount(1));
        Assert.Equal("0 slides", Pfc.Desktop.ViewModels.Options.SlideCount(0));
        Assert.Equal("6 slides", Pfc.Desktop.ViewModels.Options.SlideCount(6));
    }

    private static string Placeholders(string s) => string.Join(',', PlaceholderRegex().Matches(s).Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal));

    [GeneratedRegex(@"\{res:T ([A-Za-z0-9.]+)\}")]
    private static partial Regex XamlKey();

    [GeneratedRegex(@"Loc\.(?:Get|Format)\(""([A-Za-z0-9.]+)""")]
    private static partial Regex CodeKey();

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex PlaceholderRegex();

    [GeneratedRegex(@"\b(Text|Content|Header|PlaceholderText|ToolTip\.Tip|AutomationProperties\.Name)=""([^""]*)""")]
    private static partial Regex VisibleAttribute();

    [GeneratedRegex(@"^(Ctrl\+[A-Za-z]+|F[1-4]|[SML]|V1 R V2 R|nl, en|[0-9!× ]*|!)$")]
    private static partial Regex Allowed();
}
