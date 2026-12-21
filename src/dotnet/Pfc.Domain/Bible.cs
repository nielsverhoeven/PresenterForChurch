// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Pfc.Domain;

/// <summary>A Bible translation (metadata only; the verses live in storage).</summary>
/// <param name="TranslationId">Short unique id, e.g. "NBV21".</param>
/// <param name="Name">Display name.</param>
/// <param name="Language">Language code (nl, en, ...).</param>
/// <param name="LicenceNote">Licence or copyright note of the text.</param>
public sealed record Bible(string TranslationId, string Name, string Language, string? LicenceNote);

/// <summary>One verse.</summary>
public sealed record BibleVerse(int Book, int Chapter, int Verse, string Text);

/// <summary>A resolved passage: the verses of a reference in one translation.</summary>
public sealed record BiblePassage(Bible Bible, BibleReference Reference, IReadOnlyList<BibleVerse> Verses);

/// <summary>A reference to a verse range. A whole chapter has StartVerse 1 and EndVerse <see cref="EndOfChapter"/>.</summary>
[JsonConverter(typeof(BibleReferenceJsonConverter))]
public sealed partial record BibleReference(int Book, int StartChapter, int StartVerse, int EndChapter, int EndVerse)
{
    /// <summary>Marker for "up to the last verse of the chapter".</summary>
    public const int EndOfChapter = int.MaxValue;

    /// <summary>True when the reference covers whole chapters.</summary>
    public bool IsWholeChapters => StartVerse == 1 && EndVerse == EndOfChapter;

    /// <summary>Parses references such as "Joh 3:16-21", "Ps 23", "1 Kor 13:4-7", "Genesis 1:1-2:3".</summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out BibleReference? reference)
    {
        reference = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string t = text.Trim().Replace('–', '-').Replace('—', '-').Replace('‑', '-');
        string rest;
        string bookText;
        Match m = BibleBooks.PrefixRegex.Match(t);
        int start = m.Success ? m.Length : 0;
        Match nm = NameRegex().Match(t, start);
        if (!nm.Success)
        {
            return false;
        }

        bookText = t[..(nm.Index + nm.Length)];
        rest = t[(nm.Index + nm.Length)..].Trim();
        if (!BibleBooks.TryFind(bookText.TrimEnd('.', ' '), out int book))
        {
            return false;
        }

        Match r = RefRegex().Match(rest);
        if (!r.Success)
        {
            return false;
        }

        int c1 = ToInt(r.Groups["c1"]);
        int? v1 = r.Groups["v1"].Success ? ToInt(r.Groups["v1"]) : null;
        int? a = r.Groups["a"].Success ? ToInt(r.Groups["a"]) : null;
        int? b = r.Groups["b"].Success ? ToInt(r.Groups["b"]) : null;
        if (c1 < 1)
        {
            return false;
        }

        BibleReference result;
        if (v1 is null)
        {
            if (b is not null)
            {
                return false;
            }

            if (BibleBooks.IsSingleChapter(book))
            {
                // "Jud 5" and "Jud 3-5" mean verses of the only chapter.
                int ev = a ?? c1;
                result = new BibleReference(book, 1, c1, 1, ev);
            }
            else
            {
                result = new BibleReference(book, c1, 1, a ?? c1, EndOfChapter);
            }
        }
        else if (a is null)
        {
            result = new BibleReference(book, c1, v1.Value, c1, v1.Value);
        }
        else if (b is null)
        {
            result = new BibleReference(book, c1, v1.Value, c1, a.Value);
        }
        else
        {
            result = new BibleReference(book, c1, v1.Value, a.Value, b.Value);
        }

        if (result.StartVerse < 1 || result.EndChapter < result.StartChapter
            || (result.EndChapter == result.StartChapter && result.EndVerse < result.StartVerse))
        {
            return false;
        }

        reference = result;
        return true;
    }

    /// <summary>Parses a reference or throws <see cref="FormatException"/>.</summary>
    public static BibleReference Parse(string text) =>
        TryParse(text, out BibleReference? r) ? r : throw new FormatException($"Not a Bible reference: '{text}'.");

    /// <summary>Canonical English text, e.g. "John 3:16-21". Parses back to the same reference.</summary>
    public override string ToString() => Format("en", false);

    /// <summary>Formats the reference with the book name in <paramref name="language"/> ("nl", "de", "fr"; otherwise English).
    /// German puts a comma between chapter and verse, the other languages a colon.</summary>
    /// <param name="language">Language code.</param>
    /// <param name="typographicDash">Use an en dash for ranges (display) instead of a hyphen (canonical).</param>
    public string Format(string? language = "en", bool typographicDash = true)
    {
        char sep = string.Equals(language, "de", StringComparison.OrdinalIgnoreCase) ? ',' : ':';
        string dash = typographicDash ? "–" : "-";
        string name = BibleBooks.Name(Book, language);
        string inv(int n) => n.ToString(CultureInfo.InvariantCulture);
        if (IsWholeChapters)
        {
            return StartChapter == EndChapter ? $"{name} {inv(StartChapter)}" : $"{name} {inv(StartChapter)}{dash}{inv(EndChapter)}";
        }

        string endVerse = EndVerse == EndOfChapter ? "end" : inv(EndVerse);
        if (StartChapter == EndChapter)
        {
            return StartVerse == EndVerse
                ? $"{name} {inv(StartChapter)}{sep}{inv(StartVerse)}"
                : $"{name} {inv(StartChapter)}{sep}{inv(StartVerse)}{dash}{endVerse}";
        }

        return $"{name} {inv(StartChapter)}{sep}{inv(StartVerse)}{dash}{inv(EndChapter)}{sep}{endVerse}";
    }

    /// <summary>True when the verse lies inside the reference.</summary>
    public bool Contains(int chapter, int verse)
    {
        if (chapter < StartChapter || chapter > EndChapter)
        {
            return false;
        }

        if (chapter == StartChapter && verse < StartVerse)
        {
            return false;
        }

        return !(chapter == EndChapter && verse > EndVerse);
    }

    private static int ToInt(Group g) =>
        int.TryParse(g.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int v) ? v : int.MaxValue - 1;

    [GeneratedRegex(@"\G\p{L}[\p{L}\. ]*?(?=\s*\d|\s*$)", RegexOptions.CultureInvariant)]
    private static partial Regex NameRegex();

    // One separator per reference: in German "3,16-18.20" the dot means "and", so mixing them is refused rather than misread.
    [GeneratedRegex(@"^(?<c1>\d+)\s*(?:(?<sep>[:,.])\s*(?<v1>\d+))?\s*(?:-\s*(?<a>\d+)\s*(?:(?(sep)\k<sep>|[:,.])\s*(?<b>\d+))?)?$", RegexOptions.CultureInvariant)]
    private static partial Regex RefRegex();
}

/// <summary>JSON form of a reference: its canonical English text.</summary>
public sealed class BibleReferenceJsonConverter : JsonConverter<BibleReference>
{
    /// <inheritdoc />
    public override BibleReference Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        BibleReference.Parse(reader.GetString() ?? string.Empty);

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, BibleReference value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}
