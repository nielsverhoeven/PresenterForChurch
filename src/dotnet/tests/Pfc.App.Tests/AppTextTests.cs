// SPDX-License-Identifier: GPL-3.0-only
using System.Text.RegularExpressions;
using Pfc.Domain;

namespace Pfc.App.Tests;

public partial class AppTextTests
{
    [Fact]
    public void Every_language_has_the_same_messages_and_placeholders()
    {
        IReadOnlyDictionary<string, string> english = AppText.Table("en");
        Assert.NotEmpty(english);
        foreach (UiLanguage language in UiLanguages.All)
        {
            IReadOnlyDictionary<string, string> table = AppText.Table(language.Code);
            Assert.Equal(english.Keys.Order(StringComparer.Ordinal), table.Keys.Order(StringComparer.Ordinal));
            foreach ((string key, string text) in english)
            {
                Assert.False(string.IsNullOrWhiteSpace(table[key]), $"{language.Code} {key}");
                Assert.Equal(Placeholders(text), Placeholders(table[key]));
            }
        }
    }

    [Fact]
    public void Every_message_the_code_uses_exists()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Pfc.App", "Pfc.App.csproj")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        string[] used = [.. Directory.EnumerateFiles(Path.Combine(dir!, "Pfc.App"), "*.cs")
            .SelectMany(f => Key().Matches(File.ReadAllText(f))).Select(m => m.Groups[1].Value).Distinct()];
        Assert.NotEmpty(used);
        Assert.Empty(used.Except(AppText.Table("en").Keys));
        Assert.Empty(AppText.Table("en").Keys.Except(used));
    }

    [Theory]
    [InlineData("en", "Sunday service")]
    [InlineData("nl", "Zondagse dienst")]
    [InlineData("de", "Sonntagsgottesdienst")]
    [InlineData("fr", "Culte du dimanche")]
    [InlineData("xx", "Sunday service")]
    public void The_first_service_is_named_in_the_language(string language, string name) =>
        Assert.Equal(name, LibraryBootstrap.DefaultServiceName(language));

    private static string Placeholders(string s) => string.Join(',', Placeholder().Matches(s).Select(m => m.Value).Order(StringComparer.Ordinal));

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"AppText\.(?:Get|Format)\(""(\w+)""")]
    private static partial Regex Key();
}
