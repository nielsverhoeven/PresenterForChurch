// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Resources;
using Pfc.Domain;

namespace Pfc.App;

/// <summary>
/// The status messages of this layer that the operator reads (<c>Resources/Messages*.resx</c>), in the language of the user
/// interface. The language is set when the application starts, like that of the desktop strings.
/// </summary>
internal static class AppText
{
    private static readonly Dictionary<string, ResourceManager> Tables = UiLanguages.All.ToDictionary(
        l => l.Code,
        l => new ResourceManager("Pfc.App.Resources.Messages" + (l.Code == UiLanguages.Default ? string.Empty : "." + l.Code), typeof(AppText).Assembly));

    /// <summary>The active language code.</summary>
    public static string Language { get; private set; } = UiLanguages.Default;

    /// <summary>Sets the active language; unknown codes fall back to English.</summary>
    public static void SetLanguage(string? code) => Language = UiLanguages.Normalize(code);

    /// <summary>The message for <paramref name="key"/> in <paramref name="language"/> (default: the active one).</summary>
    public static string Get(string key, string? language = null) =>
        Tables[UiLanguages.Normalize(language ?? Language)].GetString(key, CultureInfo.InvariantCulture)
        ?? Tables[UiLanguages.Default].GetString(key, CultureInfo.InvariantCulture)
        ?? key;

    /// <summary>The message for <paramref name="key"/> formatted with <paramref name="args"/>.</summary>
    public static string Format(string key, params object?[] args) => string.Format(CultureInfo.InvariantCulture, Get(key), args);

    /// <summary>All messages of one table, without the fallback to English (used by tests).</summary>
    internal static IReadOnlyDictionary<string, string> Table(string language) =>
        Tables[language].GetResourceSet(CultureInfo.InvariantCulture, true, false)!
            .Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
}
