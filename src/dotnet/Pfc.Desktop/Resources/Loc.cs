// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Reflection;
using System.Resources;

namespace Pfc.Desktop.Resources;

/// <summary>
/// Access to the UI strings. English is <c>Strings.resx</c>, Dutch is <c>Strings.nl.resx</c>. The language is chosen once at start-up
/// (changing it in Settings applies on restart); both tables are looked up without relying on the process culture.
/// </summary>
public static class Loc
{
    private static readonly ResourceManager English = new("Pfc.Desktop.Resources.Strings", typeof(Loc).Assembly);
    private static readonly ResourceManager Dutch = new("Pfc.Desktop.Resources.StringsNl", typeof(Loc).Assembly);

    /// <summary>The active language code: "en" or "nl".</summary>
    public static string Language { get; private set; } = "en";

    /// <summary>All supported language codes.</summary>
    public static IReadOnlyList<string> SupportedLanguages { get; } = ["en", "nl"];

    /// <summary>Sets the active language; unknown codes fall back to English.</summary>
    public static void SetLanguage(string? code) => Language = code is "nl" ? "nl" : "en";

    /// <summary>The string for <paramref name="key"/> in the active language (falls back to English, then to the key itself).</summary>
    public static string Get(string key) => Get(key, Language);

    /// <summary>The string for <paramref name="key"/> in <paramref name="language"/>.</summary>
    public static string Get(string key, string language)
    {
        string? value = null;
        if (language == "nl")
        {
            value = Dutch.GetString(key, CultureInfo.InvariantCulture);
        }

        return value ?? English.GetString(key, CultureInfo.InvariantCulture) ?? key;
    }

    /// <summary>The string for <paramref name="key"/> formatted with <paramref name="args"/>.</summary>
    public static string Format(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);

    /// <summary>Reads all keys of one table (used by tests).</summary>
    internal static IReadOnlyCollection<string> Keys(string language)
    {
        ResourceManager rm = language == "nl" ? Dutch : English;
        ResourceSet? set = rm.GetResourceSet(CultureInfo.InvariantCulture, true, false);
        return set?.Cast<System.Collections.DictionaryEntry>().Select(e => (string)e.Key).ToArray() ?? [];
    }

    internal static Assembly Assembly => typeof(Loc).Assembly;
}
