// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Resources;
using Pfc.Domain;

namespace Pfc.Import;

/// <summary>
/// The texts of the import that the operator reads (<c>Resources/ImportMessages*.resx</c>): the report and every message that
/// ends up in it. The language is passed with each call, so that runs do not depend on shared state.
/// </summary>
internal static class ImportText
{
    private static readonly Dictionary<string, ResourceManager> Tables = UiLanguages.All.ToDictionary(
        l => l.Code,
        l => new ResourceManager("Pfc.Import.Resources.ImportMessages" + (l.Code == UiLanguages.Default ? string.Empty : "." + l.Code), typeof(ImportText).Assembly));

    /// <summary>The text for <paramref name="key"/> in <paramref name="language"/>; unknown codes mean English.</summary>
    public static string Get(string key, string language) =>
        Tables[UiLanguages.Normalize(language)].GetString(key, CultureInfo.InvariantCulture)
        ?? Tables[UiLanguages.Default].GetString(key, CultureInfo.InvariantCulture)
        ?? key;

    /// <summary>The text for <paramref name="key"/> formatted with <paramref name="args"/>.</summary>
    public static string Format(string key, string language, params object?[] args) => string.Format(CultureInfo.InvariantCulture, Get(key, language), args);

    /// <summary>All texts of one table, without the fallback to English (used by tests).</summary>
    internal static IReadOnlyDictionary<string, string> Table(string language) =>
        Tables[language].GetResourceSet(CultureInfo.InvariantCulture, true, false)!
            .Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
}
