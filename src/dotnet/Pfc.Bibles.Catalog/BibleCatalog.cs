// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pfc.Bibles;

/// <summary>File format of a downloadable translation.</summary>
public enum BibleFileFormat
{
    /// <summary>Zefania XML (<c>XMLBIBLE</c>).</summary>
    Zefania,

    /// <summary>OSIS XML (<c>osis</c>), with verse containers or verse milestones.</summary>
    Osis,

    /// <summary>USFX XML (<c>usfx</c>).</summary>
    Usfx,
}

/// <summary>Where the catalogue's files and licence statements come from.</summary>
/// <param name="Name">Name of the collection.</param>
/// <param name="Url">Home page of the collection.</param>
/// <param name="Revision">The pinned revision every download URL points at; empty for a live list.</param>
/// <param name="LicencesCheckedOn">Date (ISO) on which the licence per translation was last checked; empty for a live list.</param>
public sealed record BibleCatalogSource(string Name, string Url, string Revision, string LicencesCheckedOn);

/// <summary>One translation that may be downloaded and used freely.</summary>
public sealed record BibleCatalogEntry
{
    /// <summary>Translation id in the PfC library, e.g. "KJV".</summary>
    public required string Id { get; init; }

    /// <summary>Display name.</summary>
    public required string Name { get; init; }

    /// <summary>Language tag (nl, en, pt-BR, zh-Hant, ...).</summary>
    public required string Language { get; init; }

    /// <summary>English name of the language, for grouping in a list.</summary>
    public required string LanguageName { get; init; }

    /// <summary>What the file contains: "Bible", "New Testament" or "Part of the Bible".</summary>
    public required string Scope { get; init; }

    /// <summary>Licence: "Public domain" or a Creative Commons licence without NC or ND terms.</summary>
    public required string Licence { get; init; }

    /// <summary>URL of the licence text (Creative Commons licences).</summary>
    public string? LicenceUrl { get; init; }

    /// <summary>Copyright or attribution line; required by the Creative Commons licences.</summary>
    public string? Attribution { get; init; }

    /// <summary>Something the operator should know (numbering, completeness), or the name in English.</summary>
    public string? Note { get; init; }

    /// <summary>File format.</summary>
    public required BibleFileFormat Format { get; init; }

    /// <summary>HTTPS download URL; pinned to a revision in the built-in catalogue.</summary>
    public required Uri Url { get; init; }

    /// <summary>Exact size of the file in bytes, or 0 when the source does not tell it beforehand.</summary>
    public required long Bytes { get; init; }

    /// <summary>
    /// SHA-256 of the file, lower-case hex. Null for a file of <see cref="EbibleCatalog"/>: an archive that carries its own checksum
    /// and licence statement.
    /// </summary>
    public required string? Sha256 { get; init; }

    /// <summary>True when the text is in the public domain (no attribution duty).</summary>
    [JsonIgnore]
    public bool IsPublicDomain => string.Equals(Licence, BibleCatalog.PublicDomain, StringComparison.Ordinal);

    /// <summary>The note stored with the translation and shown with it: licence, attribution and licence URL.</summary>
    [JsonIgnore]
    public string LicenceNote
    {
        get
        {
            string note = Licence;
            if (!string.IsNullOrWhiteSpace(Attribution))
            {
                note += ". " + Attribution.Trim().TrimEnd('.') + ".";
            }

            return string.IsNullOrWhiteSpace(LicenceUrl) ? note : note.TrimEnd('.') + ". " + LicenceUrl;
        }
    }
}

/// <summary>
/// The catalogue of Bible translations that PfC can download: only texts in the public domain or under a Creative Commons licence
/// that allows free use (no licence key, no purchase, no non-commercial or no-derivatives terms). The built-in catalogue
/// ships with the application (<c>catalog.json</c>): every entry is pinned to a revision of its source and carries a SHA-256.
/// <see cref="EbibleCatalog"/> makes a larger one from a live list.
/// </summary>
public sealed class BibleCatalog
{
    /// <summary>The licence text used for public-domain entries.</summary>
    public const string PublicDomain = "Public domain";

    /// <summary>The only hosts a catalogue entry may download from.</summary>
    internal static readonly string[] AllowedHosts = ["raw.githubusercontent.com"];

    private static readonly Lazy<BibleCatalog> BuiltIn = new(LoadBuiltIn);

    private BibleCatalog(BibleCatalogSource source, IReadOnlyList<BibleCatalogEntry> translations)
    {
        Source = source;
        Translations = translations;
    }

    /// <summary>The catalogue that ships with the application.</summary>
    public static BibleCatalog Default => BuiltIn.Value;

    /// <summary>Where the files come from.</summary>
    public BibleCatalogSource Source { get; }

    /// <summary>All translations, in catalogue order (Dutch and English first).</summary>
    public IReadOnlyList<BibleCatalogEntry> Translations { get; }

    /// <summary>A catalogue that was made from a live list; the maker has checked every entry.</summary>
    internal static BibleCatalog Live(BibleCatalogSource source, IReadOnlyList<BibleCatalogEntry> translations) => new(source, translations);

    /// <summary>True when a licence is one the catalogue accepts.</summary>
    public static bool IsAcceptedLicence(string? licence) =>
        licence is PublicDomain or "CC0 1.0" or "CC BY 4.0" or "CC BY-SA 4.0" or "CC BY 3.0 BR";

    /// <summary>Finds an entry by id (case-insensitive), or null.</summary>
    public BibleCatalogEntry? Find(string? id) =>
        Translations.FirstOrDefault(t => string.Equals(t.Id, id?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The entries of one language: "pt" also matches "pt-BR"; "pt-BR" matches only itself.</summary>
    public IReadOnlyList<BibleCatalogEntry> ForLanguage(string language)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        string l = language.Trim();
        return [.. Translations.Where(t => string.Equals(t.Language, l, StringComparison.OrdinalIgnoreCase)
                                           || t.Language.StartsWith(l + "-", StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>Parses and validates a catalogue document. Throws <see cref="FormatException"/> when an entry breaks a rule.</summary>
    public static BibleCatalog Parse(Stream json)
    {
        ArgumentNullException.ThrowIfNull(json);
        CatalogDocument? doc;
        try
        {
            doc = JsonSerializer.Deserialize(json, CatalogJson.Default.CatalogDocument);
        }
        catch (JsonException ex)
        {
            throw new FormatException("The Bible catalogue is not valid JSON: " + ex.Message, ex);
        }

        if (doc?.Source is null || doc.Translations is null || doc.Version != 1)
        {
            throw new FormatException("The Bible catalogue has no source, no translations or an unknown version.");
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (BibleCatalogEntry e in doc.Translations)
        {
            Validate(e);
            if (!ids.Add(e.Id))
            {
                throw new FormatException($"Bible catalogue: id '{e.Id}' occurs twice.");
            }
        }

        return new BibleCatalog(doc.Source, doc.Translations);
    }

    private static void Validate(BibleCatalogEntry e)
    {
        static FormatException Bad(BibleCatalogEntry e, string why) => new($"Bible catalogue entry '{e.Id}': {why}.");

        if (string.IsNullOrWhiteSpace(e.Id) || e.Id.Length > 16 || !e.Id.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c)))
        {
            throw Bad(e, "the id must be 1-16 upper-case letters or digits");
        }

        if (string.IsNullOrWhiteSpace(e.Name) || string.IsNullOrWhiteSpace(e.Language) || string.IsNullOrWhiteSpace(e.LanguageName)
            || string.IsNullOrWhiteSpace(e.Scope))
        {
            throw Bad(e, "name, language, language name and scope are required");
        }

        if (!IsAcceptedLicence(e.Licence))
        {
            throw Bad(e, $"licence '{e.Licence}' is not an accepted free licence");
        }

        if (!e.IsPublicDomain && (string.IsNullOrWhiteSpace(e.Attribution) || string.IsNullOrWhiteSpace(e.LicenceUrl)))
        {
            throw Bad(e, "a Creative Commons text needs an attribution line and a licence URL");
        }

        if (e.Url is null || !e.Url.IsAbsoluteUri || e.Url.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(e.Url.UserInfo)
            || !AllowedHosts.Contains(e.Url.Host, StringComparer.OrdinalIgnoreCase))
        {
            throw Bad(e, "the URL must be https on an allowed host");
        }

        if (e.Bytes <= 0 || e.Bytes > BibleFileFetcher.MaxFileBytes)
        {
            throw Bad(e, "the size is missing or too large");
        }

        if (e.Sha256 is not { Length: 64 } || !e.Sha256.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f'))
        {
            throw Bad(e, "the SHA-256 must be 64 lower-case hex digits");
        }
    }

    private static BibleCatalog LoadBuiltIn()
    {
        using Stream s = typeof(BibleCatalog).Assembly.GetManifestResourceStream("Pfc.Bibles.catalog.json")
                         ?? throw new InvalidOperationException("The built-in Bible catalogue is missing.");
        return Parse(s);
    }
}

internal sealed record CatalogDocument(int Version, BibleCatalogSource? Source, IReadOnlyList<BibleCatalogEntry>? Translations);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
    PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(CatalogDocument))]
internal sealed partial class CatalogJson : JsonSerializerContext;
