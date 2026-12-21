// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Frozen;
using System.Globalization;
using System.Resources;
using Pfc.Domain;

namespace Pfc.Desktop.Resources;

/// <summary>
/// Access to the UI strings. The strings live in several tables: the general table <c>Strings</c> and one table per area of the
/// window in <c>Resources/Areas</c> (<see cref="Areas"/>), so that the areas can be worked on at the same time. Of every table
/// English is <c>&lt;Table&gt;.resx</c> and every other language of <see cref="UiLanguages"/> is <c>&lt;Table&gt;.&lt;code&gt;.resx</c>.
/// A key exists in exactly one table; keys of an area table start with the name of the area and a dot.
/// The language is chosen once at start-up (changing it in Settings applies on restart); the tables are looked up without
/// relying on the process culture.
/// </summary>
public static class Loc
{
    /// <summary>The name of the general table.</summary>
    public const string GeneralTable = "Strings";

    /// <summary>The areas of the window that have a table of their own, <c>Resources/Areas/&lt;Area&gt;.resx</c>.</summary>
    public static IReadOnlyList<string> Areas { get; } = ["Shell", "Sources", "Slides", "Live", "Settings", "Edit", "Bible"];

    /// <summary>All tables: the general one first, then one per area (<c>Areas.Shell</c>, ...).</summary>
    public static IReadOnlyList<string> TableNames { get; } = [GeneralTable, .. Areas.Select(a => "Areas." + a)];

    // Per language all tables merged into one dictionary, built on first use and never changed after that.
    private static readonly Dictionary<string, Lazy<FrozenDictionary<string, string>>> Merged = UiLanguages.All.ToDictionary(
        l => l.Code,
        l => new Lazy<FrozenDictionary<string, string>>(() => Merge(l.Code)));

    /// <summary>The active language code.</summary>
    public static string Language { get; private set; } = UiLanguages.Default;

    /// <summary>Sets the active language; unknown codes fall back to English.</summary>
    public static void SetLanguage(string? code) => Language = UiLanguages.Normalize(code);

    /// <summary>The string for <paramref name="key"/> in the active language (falls back to English, then to the key itself).</summary>
    public static string Get(string key) => Get(key, Language);

    /// <summary>The string for <paramref name="key"/> in <paramref name="language"/>.</summary>
    public static string Get(string key, string language) =>
        Merged[UiLanguages.Normalize(language)].Value.TryGetValue(key, out string? value) ? value
        : Merged[UiLanguages.Default].Value.TryGetValue(key, out string? english) ? english
        : key;

    /// <summary>The string for <paramref name="key"/> formatted with <paramref name="args"/>.</summary>
    public static string Format(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);

    /// <summary>All strings of one language over all tables, without the fallback to English (used by tests).</summary>
    internal static IReadOnlyDictionary<string, string> Table(string language) => Merged[language].Value;

    /// <summary>The strings of one table (a name of <see cref="TableNames"/>) in one language, without any fallback (used by tests).</summary>
    internal static IReadOnlyDictionary<string, string> Table(string table, string language)
    {
        string name = "Pfc.Desktop.Resources." + table + (language == UiLanguages.Default ? string.Empty : "." + language);
        var manager = new ResourceManager(name, typeof(Loc).Assembly);
        return manager.GetResourceSet(CultureInfo.InvariantCulture, true, false)!
            .Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
    }

    private static FrozenDictionary<string, string> Merge(string language)
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string table in TableNames)
        {
            foreach ((string key, string value) in Table(table, language))
            {
                // A key belongs to one table (ResourceTests rejects a second one); the first table wins if it ever happens.
                all.TryAdd(key, value);
            }
        }

        return all.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
