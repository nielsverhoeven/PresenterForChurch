// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Resources;
using Pfc.Domain;

namespace Pfc.Desktop.Resources;

/// <summary>
/// Access to the UI strings. English is <c>Strings.resx</c>, every other language of <see cref="UiLanguages"/> is
/// <c>Strings.&lt;code&gt;.resx</c>. The language is chosen once at start-up (changing it in Settings applies on restart); the
/// tables are looked up without relying on the process culture.
/// </summary>
public static class Loc
{
    private static readonly Dictionary<string, ResourceManager> Tables = UiLanguages.All.ToDictionary(
        l => l.Code,
        l => new ResourceManager("Pfc.Desktop.Resources.Strings" + (l.Code == UiLanguages.Default ? string.Empty : "." + l.Code), typeof(Loc).Assembly));

    /// <summary>The active language code.</summary>
    public static string Language { get; private set; } = UiLanguages.Default;

    /// <summary>Sets the active language; unknown codes fall back to English.</summary>
    public static void SetLanguage(string? code) => Language = UiLanguages.Normalize(code);

    /// <summary>The string for <paramref name="key"/> in the active language (falls back to English, then to the key itself).</summary>
    public static string Get(string key) => Get(key, Language);

    /// <summary>The string for <paramref name="key"/> in <paramref name="language"/>.</summary>
    public static string Get(string key, string language) =>
        Tables[UiLanguages.Normalize(language)].GetString(key, CultureInfo.InvariantCulture)
        ?? Tables[UiLanguages.Default].GetString(key, CultureInfo.InvariantCulture)
        ?? key;

    /// <summary>The string for <paramref name="key"/> formatted with <paramref name="args"/>.</summary>
    public static string Format(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);

    /// <summary>All strings of one table, without the fallback to English (used by tests).</summary>
    internal static IReadOnlyDictionary<string, string> Table(string language) =>
        Tables[language].GetResourceSet(CultureInfo.InvariantCulture, true, false)!
            .Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
}
