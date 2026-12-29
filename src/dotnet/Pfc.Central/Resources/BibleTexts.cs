// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Bibles;

namespace Pfc.Central.Resources;

/// <summary>What the catalogue of free Bibles says in English, in the language of the person; a text without a translation stays English.</summary>
public static class BibleTexts
{
    public static string Language(BibleCatalogEntry entry, UiText text) => Find("Bibles.Language." + entry.Language, text) ?? entry.LanguageName;

    public static string Scope(BibleCatalogEntry entry, UiText text) => entry.Scope switch
    {
        "Bible" => text["Bibles.Scope.Bible"],
        "New Testament" => text["Bibles.Scope.NewTestament"],
        "Part of the Bible" => text["Bibles.Scope.Part"],
        _ => entry.Scope,
    };

    public static string Licence(BibleCatalogEntry entry, UiText text) => entry.IsPublicDomain ? text["Bibles.Licence.PublicDomain"] : entry.Licence;

    /// <summary>What to know about the file, or null.</summary>
    public static string? Note(BibleCatalogEntry entry, UiText text) =>
        string.IsNullOrWhiteSpace(entry.Note) ? null : Find("Bibles.Note." + entry.Id, text)
            ?? (entry.Note == EbibleCatalog.UnitedKingdomNote ? text["Bibles.Note.KJV"] : entry.Note);

    /// <summary>Key of the text for a failed download, with the name and the detail as arguments; null when there is none.</summary>
    internal static string? ErrorKey(BibleDownloadError error) =>
        "Bibles.Error." + error is var key && UiStrings.Get(key, null) != key ? key : null;

    private static string? Find(string key, UiText text) => text[key] is var found && found != key ? found : null;
}
