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
        while (dir is not null && !File.Exists(Path.Combine(dir, "Pfc.Desktop", "Pfc.Desktop.csproj")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        return Path.Combine(dir ?? throw new InvalidOperationException("src/dotnet not found"), "Pfc.Desktop");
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

    [Fact]
    public void The_language_choice_lists_every_language_and_unknown_codes_become_English()
    {
        Assert.Equal(["English", "Nederlands", "Deutsch", "Français"], Pfc.Desktop.ViewModels.Options.Languages().Select(o => o.Name));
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
        Assert.Equal("Dienst", Loc.Get("Top.Service", "nl"));
        Assert.Equal("Refrein", Loc.Get("Section.Chorus", "nl"));
        Assert.Equal("Couplet", Loc.Get("Section.Verse", "nl"));
        Assert.Equal("Brug", Loc.Get("Section.Bridge", "nl"));
        Assert.Equal("Bijbel", Loc.Get("Library.Bible", "nl"));
        Assert.Equal("Thema's", Loc.Get("Screen.Themes", "nl"));
        Assert.Equal("Uitvoer", Loc.Get("Screen.Outputs", "nl"));
        Assert.Equal("Gottesdienst", Loc.Get("Top.Service", "de"));
        Assert.Equal("Strophe", Loc.Get("Section.Verse", "de"));
        Assert.Equal("Culte", Loc.Get("Top.Service", "fr"));
        Assert.Equal("Couplet", Loc.Get("Section.Verse", "fr"));
        Assert.Equal("Blank", Loc.Get("Top.Blank", "en"));
        Assert.Equal("Clear", Loc.Get("Prompt.Clear", "en"));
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
