// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Domain;

/// <summary>A language of the user interface.</summary>
/// <param name="Code">Two-letter language code; also the suffix of the <c>.resx</c> files.</param>
/// <param name="NativeName">The name in the language itself, as the language choice shows it.</param>
public sealed record UiLanguage(string Code, string NativeName);

/// <summary>The languages of the user interface. To add one: add it here and add a <c>.resx</c> file per string table.</summary>
public static class UiLanguages
{
    /// <summary>The source language and the fallback for unknown codes.</summary>
    public const string Default = "en";

    /// <summary>All languages, in the order in which the choice lists them.</summary>
    public static IReadOnlyList<UiLanguage> All { get; } =
    [
        new(Default, "English"),
        new("nl", "Nederlands"),
        new("de", "Deutsch"),
        new("fr", "Français"),
    ];

    /// <summary>A supported code: <paramref name="code"/> itself, or <see cref="Default"/> when it is null or unknown.</summary>
    public static string Normalize(string? code) => All.FirstOrDefault(l => l.Code == code)?.Code ?? Default;
}
