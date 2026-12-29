// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using System.Text.Json;
using Pfc.Central.Contracts;
using Pfc.Domain;

namespace Pfc.Central.Services;

/// <summary>A validated payload in its canonical form, with what the store derives from it.</summary>
internal sealed record CanonicalPayload(string Name, string Json, string SearchText, string ContentHash, bool NeedsBlob);

internal static class Payloads
{
    /// <summary>Round-trips a typed payload through the protocol JSON, validates it and derives name, search text and hash.</summary>
    public static CanonicalPayload Canonicalize(string kind, object payload, string? blobHash) => kind switch
    {
        ItemKinds.Song => Song(Typed<SongPayload>(payload), blobHash),
        ItemKinds.Theme => Theme(Typed<ThemePayload>(payload), blobHash),
        ItemKinds.Bible => Bible(Typed<BiblePayload>(payload), blobHash),
        ItemKinds.Media => Media(Typed<MediaPayload>(payload), blobHash),
        ItemKinds.Service => Service(Typed<ServicePayload>(payload), blobHash),
        _ => throw new CentralException(ErrorCodes.BadRequest, "Unknown kind of item."),
    };

    /// <summary>The typed payload of JSON from a device; refuses anything that is not an object of the shape of the kind.</summary>
    public static object Parse(string kind, JsonElement? element)
    {
        object? payload = kind switch
        {
            ItemKinds.Song => CentralJson.Read<SongPayload>(element),
            ItemKinds.Theme => CentralJson.Read<ThemePayload>(element),
            ItemKinds.Bible => CentralJson.Read<BiblePayload>(element),
            ItemKinds.Media => CentralJson.Read<MediaPayload>(element),
            ItemKinds.Service => CentralJson.Read<ServicePayload>(element),
            _ => null,
        };
        return payload ?? throw Invalid("The payload does not have the shape of its kind.");
    }

    private static T Typed<T>(object payload)
        where T : class
    {
        if (payload is not T typed)
        {
            throw Invalid($"The payload is not a {typeof(T).Name}.");
        }

        try
        {
            return JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(typed, CentralJson.Options), CentralJson.Options)
                ?? throw Invalid("The payload is empty.");
        }
        catch (Exception ex) when (ex is JsonException or FormatException or NotSupportedException or ArgumentException or NullReferenceException)
        {
            throw Invalid("The payload cannot be read.");
        }
    }

    private static CanonicalPayload Song(SongPayload p, string? blobHash)
    {
        Require(p.Authors is not null && p.Authors.All(a => a is not null), "authors");
        Require(p.Sections is not null && p.Sections.All(s => s is not null && Enum.IsDefined(s.Kind) && s.Lines is not null && s.Lines.All(l => l is not null)), "sections");
        Require(p.Arrangements is not null && p.Arrangements.All(a => a is not null && a.Name is not null && a.SectionLabels is not null && a.SectionLabels.All(l => l is not null)), "arrangements");
        string name = RequireName(p.Title, "Errors.Needs.Song");
        string firstLine = p.Sections!.SelectMany(s => s.Lines).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? string.Empty;
        string search = Search([p.Title, firstLine, p.Songbook, p.SongbookNumber?.ToString(CultureInfo.InvariantCulture), .. p.Authors!, p.CcliNumber]);
        return Done(ItemKinds.Song, p, name, search, blobHash, needsBlob: false);
    }

    private static CanonicalPayload Theme(ThemePayload p, string? blobHash)
    {
        Theme t = p.Theme ?? throw InvalidField("theme");
        Require(IsStyle(t.Text) && IsStyle(t.FooterStyle) && t.Margins is not null && t.BackgroundColor is not null && Enum.IsDefined(t.VerticalAlignment), "theme");
        Require(Enum.IsDefined(t.Kind) && ThemeLayout.AreValid(t.Blocks) && ThemeLayout.AreValid(t.TitleBlocks), "theme");
        string name = RequireName(t.Name, "Errors.Needs.Theme");

        // A theme travels without the local id and image path.
        return Done(ItemKinds.Theme, ThemePayload.From(t, p.BackgroundMediaId), name, Search([name]), blobHash, needsBlob: false);
    }

    private static bool IsStyle(TextStyle? s) =>
        s is { FontFamily: not null, Color: not null } && Enum.IsDefined(s.Alignment)
        && s.Shadow is null or { Color: not null } && s.Outline is null or { Color: not null };

    private static CanonicalPayload Bible(BiblePayload p, string? blobHash)
    {
        string name = RequireName(p.Name, "Errors.Needs.Bible");
        Require(!string.IsNullOrWhiteSpace(p.TranslationId), "translationId");
        Require(p.Language is not null, "language");
        Require(p.VerseCount >= 0, "verseCount");
        Require(p.Format == BiblePayload.ZefaniaXml, "format");
        return Done(ItemKinds.Bible, p, name, Search([name, p.TranslationId, p.Language]), blobHash, needsBlob: true);
    }

    private static CanonicalPayload Media(MediaPayload p, string? blobHash)
    {
        string name = RequireName(p.FileName, "Errors.Needs.File");

        // The application writes the file under this name: no folders, on any system.
        Require(p.FileName.IndexOfAny(['/', '\\', ':']) < 0 && p.FileName is not ("." or "..") && !p.FileName.Any(char.IsControl), "fileName");
        Require(p.MediaType is "image" or "video" or "audio" or "other", "mediaType");
        Require(p.Tags is not null && p.Tags.All(t => t is not null), "tags");
        return Done(ItemKinds.Media, p, name, Search([p.FileName, .. p.Tags!]), blobHash, needsBlob: true);
    }

    private static CanonicalPayload Service(ServicePayload p, string? blobHash)
    {
        string name = RequireName(p.Name, "Errors.Needs.Service");
        Require(Enum.IsDefined(p.Status), "status");
        Require(p.People is not null && p.People.All(x => x is { Role: not null, Name: not null }), "people");
        Require(p.Entries is not null && p.Entries.All(e => e is not null && e.Id is not null && Enum.IsDefined(e.Kind) && e.Slides is not null && e.Slides.All(s => s is not null)), "entries");
        string search = Search([name, p.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), .. p.People!.Select(x => x.Name)]);
        return Done(ItemKinds.Service, p, name, search, blobHash, needsBlob: false);
    }

    private static CanonicalPayload Done<T>(string kind, T payload, string name, string search, string? blobHash, bool needsBlob)
    {
        if (!needsBlob && blobHash is not null)
        {
            throw Invalid("This kind of item has no file.");
        }

        byte[] json = JsonSerializer.SerializeToUtf8Bytes(payload, CentralJson.Options);
        if (json.Length > SyncProtocol.MaxPayloadBytes)
        {
            throw CentralException.Refused(ErrorCodes.TooLarge, "Errors.ItemTooLarge");
        }

        return new CanonicalPayload(name, Encoding.UTF8.GetString(json), search, CentralJson.ContentHash(kind, payload, blobHash), needsBlob);
    }

    private static string Search(IEnumerable<string?> parts) =>
        string.Join(' ', parts.Select(TextFolding.Fold).Where(p => p.Length > 0));

    private static string RequireName(string? name, string textKey) =>
        string.IsNullOrWhiteSpace(name) ? throw CentralException.Refused(ErrorCodes.InvalidPayload, textKey) : name.Trim();

    private static void Require(bool ok, string field)
    {
        if (!ok)
        {
            throw InvalidField(field);
        }
    }

    private static CentralException InvalidField(string field) => Invalid($"The value of \"{field}\" is missing or not valid.");

    private static CentralException Invalid(string message) => new(ErrorCodes.InvalidPayload, message);
}
