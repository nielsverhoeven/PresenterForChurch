// SPDX-License-Identifier: GPL-3.0-only
using System.Collections;
using System.Collections.Frozen;
using System.Globalization;
using System.Resources;
using Pfc.Central.Services;
using Pfc.Domain;

namespace Pfc.Central.Resources;

/// <summary>
/// The texts of the web pages, in tables per area: English in <c>&lt;Area&gt;.resx</c>, every other language of
/// <see cref="UiLanguages"/> in <c>&lt;Area&gt;.&lt;code&gt;.resx</c>. A key starts with the name of its area and a dot.
/// Looked up without the process culture: the server runs with invariant globalization.
/// </summary>
public static class UiStrings
{
    /// <summary>The tables.</summary>
    public static IReadOnlyList<string> Areas { get; } =
        ["Common", "Account", "Admin", "Errors", "Songs", "SongSelect", "Bibles", "Media", "Services", "Themes"];

    private static readonly Dictionary<string, Lazy<FrozenDictionary<string, string>>> Merged = UiLanguages.All.ToDictionary(
        l => l.Code,
        l => new Lazy<FrozenDictionary<string, string>>(
            () => Areas.SelectMany(area => Table(area, l.Code)).ToFrozenDictionary(StringComparer.Ordinal)));

    /// <summary>The text in <paramref name="language"/>; falls back to English and then to the key.</summary>
    public static string Get(string key, string? language) =>
        Merged[UiLanguages.Normalize(language)].Value.TryGetValue(key, out string? value) ? value
        : Merged[UiLanguages.Default].Value.TryGetValue(key, out string? english) ? english
        : key;

    /// <summary>The text with its placeholders filled in.</summary>
    public static string Format(string key, string? language, params object?[] args) =>
        args.Length == 0 ? Get(key, language) : string.Format(CultureInfo.InvariantCulture, Get(key, language), args);

    /// <summary>One table in one language, without any fallback.</summary>
    internal static IReadOnlyDictionary<string, string> Table(string area, string language)
    {
        string name = "Pfc.Central.Resources." + area + (language == UiLanguages.Default ? string.Empty : "." + language);
        return new ResourceManager(name, typeof(UiStrings).Assembly).GetResourceSet(CultureInfo.InvariantCulture, true, false)!
            .Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!, StringComparer.Ordinal);
    }
}

/// <summary>
/// The texts in the language of the person who looks at the page; pages have it as <c>T</c>. One per request and one per circuit:
/// <see cref="LanguageMiddleware"/> sets the language of a request, <c>Routes.razor</c> hands it on to the circuit.
/// </summary>
public sealed class UiText
{
    /// <summary>The language code.</summary>
    public string Language { get; private set; } = UiLanguages.Default;

    public string this[string key] => UiStrings.Get(key, Language);

    public string this[string key, params object?[] args] => UiStrings.Format(key, Language, args);

    public void Use(string? language) => Language = UiLanguages.Normalize(language);

    /// <summary>What a refusal says to the person.</summary>
    public string Of(CentralException refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return refusal.TextKey is { } key ? this[key, refusal.TextArguments] : refusal.Message;
    }

    /// <summary>"1 song" or "3 songs": the text <c>key.One</c> or <c>key.Many</c> with the number filled in.</summary>
    public string Count(string key, long number) => this[key + (number == 1 || (number == 0 && Language == "fr") ? ".One" : ".Many"), number];
}
