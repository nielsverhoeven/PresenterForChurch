// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;

namespace Pfc.Bibles;

/// <summary>
/// The second, larger catalogue: the translations that eBible.org offers. That list and its files change all the time, so it is
/// fetched when someone asks for it instead of shipped with the application. The licence rule is the same as for the built-in
/// catalogue: only texts in the public domain, CC BY and CC BY-SA get through, and <see cref="BibleFileFetcher"/> checks the
/// licence again in the downloaded file.
/// </summary>
public static class EbibleCatalog
{
    /// <summary>Name of the source, for messages.</summary>
    public const string SourceName = "eBible.org";

    /// <summary>The list of all translations.</summary>
    public static readonly Uri ListUrl = new("https://ebible.org/Scriptures/translations.csv");

    /// <summary>The note at editions of the King James Version, the same words as in the built-in catalogue.</summary>
    public const string UnitedKingdomNote = "Public domain outside the United Kingdom.";

    /// <summary>Upper bound for the list (it is under 1 MB).</summary>
    internal const int MaxListBytes = 8 * 1024 * 1024;

    // eBible.org states the public domain for the United States. These translators died less than 70 years ago, so that the text
    // is probably still protected in the European Union: S. H. Hooke (1968), I. Šarić (1960) and D. Cornilescu (1975).
    private static readonly HashSet<string> Withheld = new(StringComparer.OrdinalIgnoreCase) { "engBBE", "hrv", "ron1924" };

    // The Crown's rights in the King James Version; the built-in catalogue gives the same note.
    private static readonly HashSet<string> NotFreeInUnitedKingdom = new(StringComparer.OrdinalIgnoreCase) { "eng-kjv", "eng-kjv2006", "engkjvcpb" };

    // ISO 639-3 code: the tag that the library uses, and one English name (the list spells names in several ways).
    private static readonly Dictionary<string, (string Tag, string Name)> Languages = new(StringComparer.Ordinal)
    {
        ["afr"] = ("af", "Afrikaans"), ["arb"] = ("ar", "Arabic"), ["asm"] = ("as", "Assamese"), ["bel"] = ("be", "Belarusian"),
        ["ben"] = ("bn", "Bengali"), ["bre"] = ("br", "Breton"), ["bul"] = ("bg", "Bulgarian"), ["cat"] = ("ca", "Catalan"),
        ["ces"] = ("cs", "Czech"), ["cmn"] = ("zh", "Chinese"), ["cym"] = ("cy", "Welsh"), ["dan"] = ("da", "Danish"),
        ["deu"] = ("de", "German"), ["ekk"] = ("et", "Estonian"), ["ell"] = ("el", "Greek"), ["eng"] = ("en", "English"),
        ["epo"] = ("eo", "Esperanto"), ["eus"] = ("eu", "Basque"), ["ewe"] = ("ee", "Ewe"), ["fin"] = ("fi", "Finnish"),
        ["fra"] = ("fr", "French"), ["fry"] = ("fy", "Frisian"), ["gle"] = ("ga", "Irish"), ["guj"] = ("gu", "Gujarati"),
        ["hat"] = ("ht", "Haitian Creole"), ["hau"] = ("ha", "Hausa"), ["heb"] = ("he", "Hebrew"), ["hin"] = ("hi", "Hindi"),
        ["hrv"] = ("hr", "Croatian"), ["hun"] = ("hu", "Hungarian"), ["hye"] = ("hy", "Armenian"), ["ibo"] = ("ig", "Igbo"),
        ["ind"] = ("id", "Indonesian"), ["isl"] = ("is", "Icelandic"), ["ita"] = ("it", "Italian"), ["jpn"] = ("ja", "Japanese"),
        ["kan"] = ("kn", "Kannada"), ["kat"] = ("ka", "Georgian"), ["khm"] = ("km", "Khmer"), ["kik"] = ("ki", "Gikuyu"),
        ["kin"] = ("rw", "Kinyarwanda"), ["kor"] = ("ko", "Korean"), ["lat"] = ("la", "Latin"), ["lav"] = ("lv", "Latvian"),
        ["lin"] = ("ln", "Lingala"), ["lit"] = ("lt", "Lithuanian"), ["lug"] = ("lg", "Luganda"), ["mal"] = ("ml", "Malayalam"),
        ["mar"] = ("mr", "Marathi"), ["mya"] = ("my", "Burmese"), ["nde"] = ("nd", "Ndebele"), ["nld"] = ("nl", "Dutch"),
        ["nno"] = ("nn", "Norwegian Nynorsk"), ["nob"] = ("no", "Norwegian"), ["npi"] = ("ne", "Nepali"), ["nya"] = ("ny", "Chichewa"),
        ["ory"] = ("or", "Odia"), ["pan"] = ("pa", "Punjabi"), ["pes"] = ("fa", "Persian"), ["pol"] = ("pl", "Polish"),
        ["por"] = ("pt", "Portuguese"), ["ron"] = ("ro", "Romanian"), ["rus"] = ("ru", "Russian"), ["san"] = ("sa", "Sanskrit"),
        ["slk"] = ("sk", "Slovak"), ["slv"] = ("sl", "Slovenian"), ["sna"] = ("sn", "Shona"), ["som"] = ("so", "Somali"),
        ["spa"] = ("es", "Spanish"), ["sqi"] = ("sq", "Albanian"), ["srp"] = ("sr", "Serbian"), ["swe"] = ("sv", "Swedish"),
        ["swh"] = ("sw", "Swahili"), ["tam"] = ("ta", "Tamil"), ["tel"] = ("te", "Telugu"), ["tgl"] = ("tl", "Tagalog"),
        ["tha"] = ("th", "Thai"), ["ton"] = ("to", "Tongan"), ["tsn"] = ("tn", "Tswana"), ["tur"] = ("tr", "Turkish"),
        ["twi"] = ("tw", "Twi"), ["uig"] = ("ug", "Uyghur"), ["ukr"] = ("uk", "Ukrainian"), ["urd"] = ("ur", "Urdu"),
        ["vie"] = ("vi", "Vietnamese"), ["xho"] = ("xh", "Xhosa"), ["ydd"] = ("yi", "Yiddish"), ["yor"] = ("yo", "Yoruba"),
        ["zul"] = ("zu", "Zulu"),
    };

    private static readonly string[] RequiredColumns =
    [
        "languageCode", "translationId", "languageName", "languageNameInEnglish", "title", "shortTitle", "Redistributable", "downloadable",
        "Copyright", "license", "OTbooks", "NTbooks", "DCbooks",
    ];

    /// <summary>Fetches the list and keeps what may be used freely.</summary>
    /// <param name="http">HTTP client, owned by the caller; <see cref="BibleFileFetcher.CreateHttpClient"/> makes a suitable one.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <exception cref="BibleDownloadException">The list could not be fetched or read.</exception>
    public static async Task<BibleCatalog> FetchAsync(HttpClient http, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            using HttpResponseMessage response = await BibleFileFetcher.GetAsync(http, ListUrl, SourceName, limit.Token).ConfigureAwait(false);
            using var list = new MemoryStream();
            Stream body = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            await using (body.ConfigureAwait(false))
            {
                byte[] buffer = new byte[1 << 16];
                int read;
                while ((read = await body.ReadAsync(buffer, limit.Token).ConfigureAwait(false)) > 0)
                {
                    if (list.Length + read > MaxListBytes)
                    {
                        throw new BibleDownloadException(BibleDownloadError.TooLarge, SourceName, $"The list of {SourceName} is larger than expected.");
                    }

                    list.Write(buffer, 0, read);
                }
            }

            list.Position = 0;
            return Parse(list);
        }
        catch (FormatException ex)
        {
            throw new BibleDownloadException(BibleDownloadError.Conversion, SourceName, $"The list of {SourceName} could not be read: {ex.Message}", ex.Message, ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // Nothing is written to a disk here, so an IOException is a broken connection too.
            throw new BibleDownloadException(BibleDownloadError.Network, SourceName, $"Downloading the list of {SourceName} failed: {ex.Message}", ex.Message,
                ex is IOException ? new HttpRequestException(ex.Message, ex) : ex);
        }
    }

    /// <summary>
    /// Reads the list (CSV with a header line). Rows that may not be downloaded and used freely, and rows that cannot be read, are
    /// left out.
    /// </summary>
    /// <exception cref="FormatException">This is not the list, or it holds no usable translation.</exception>
    public static BibleCatalog Parse(Stream csv)
    {
        ArgumentNullException.ThrowIfNull(csv);
        using var reader = new StreamReader(csv, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        using IEnumerator<List<string>> rows = ReadCsv(reader).GetEnumerator();
        if (!rows.MoveNext())
        {
            throw new FormatException("the list is empty");
        }

        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < rows.Current.Count; i++)
        {
            columns.TryAdd(rows.Current[i].Trim(), i);
        }

        if (RequiredColumns.FirstOrDefault(c => !columns.ContainsKey(c)) is { } missing)
        {
            throw new FormatException($"the column '{missing}' is missing");
        }

        var usable = new List<(BibleCatalogEntry Entry, string Code)>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        while (rows.MoveNext())
        {
            List<string> row = rows.Current;
            string Field(string column) => columns[column] is var i && i < row.Count ? Clean(row[i]) : string.Empty;
            if (ToEntry(Field) is { } entry && ids.Add(entry.Id))
            {
                usable.Add((entry, Field("languageCode")));
            }
        }

        if (usable.Count == 0)
        {
            throw new FormatException("the list holds no translation that may be used freely");
        }

        // One name per language: the list writes some names in the language itself or with a typing error.
        Dictionary<string, string> names = usable.GroupBy(u => u.Code, StringComparer.Ordinal).ToDictionary(g => g.Key, g =>
            Languages.TryGetValue(g.Key, out (string Tag, string Name) known) ? known.Name
                : g.GroupBy(u => u.Entry.LanguageName, StringComparer.Ordinal)
                    .OrderBy(n => n.Key.All(char.IsAscii) ? 0 : 1).ThenByDescending(n => n.Count()).ThenBy(n => n.Key, StringComparer.Ordinal).First().Key,
            StringComparer.Ordinal);

        // Dutch and English first, like the built-in catalogue; then by the name of the language.
        IEnumerable<BibleCatalogEntry> sorted = usable
            .Select(u => u.Entry with { LanguageName = names[u.Code] })
            .OrderBy(e => e.Language switch { "nl" => 0, "en" => 1, _ => 2 })
            .ThenBy(e => e.LanguageName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Scope switch { "Bible" => 0, "New Testament" => 1, _ => 2 })
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase);
        return BibleCatalog.Live(new BibleCatalogSource(SourceName, "https://ebible.org/", string.Empty, string.Empty), [.. sorted]);
    }

    private static BibleCatalogEntry? ToEntry(Func<string, string> field)
    {
        string id = field("translationId");
        string code = field("languageCode");
        if (id.Length is < 2 or > 14 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') || code.Length != 3 || !code.All(char.IsAsciiLetterLower)
            || Withheld.Contains(id) || !IsTrue(field("Redistributable")) || !IsTrue(field("downloadable")))
        {
            return null;
        }

        // The list has no licence version; the statement in the file must say 4.0 before the text is used.
        (string? licence, string? url) = field("license") switch
        {
            "Public Domain" => (BibleCatalog.PublicDomain, null),
            "Creative Commons Attribution" => ("CC BY 4.0", "https://creativecommons.org/licenses/by/4.0/"),
            "Creative Commons Attribution Share Alike" => ("CC BY-SA 4.0", "https://creativecommons.org/licenses/by-sa/4.0/"),
            _ => default((string?, string?)),
        };
        string copyright = field("Copyright");
        string shortTitle = field("shortTitle");
        string name = field("title") is { Length: > 0 } title ? title : shortTitle;
        int books = Number(field("OTbooks")) + Number(field("NTbooks"));
        if (licence is null || name.Length == 0 || books == 0 || (url is not null && copyright.Length == 0))
        {
            return null;
        }

        // An id that means another translation in the built-in catalogue must not be taken for that one.
        string own = string.Concat(id.Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant();
        if (BibleCatalog.Default.Find(own) is not null)
        {
            own += "EB";
        }

        string languageName = field("languageNameInEnglish") is { Length: > 0 } english ? english : field("languageName") is { Length: > 0 } local ? local : code;
        return new BibleCatalogEntry
        {
            Id = own,
            Name = name,
            Language = Languages.TryGetValue(code, out (string Tag, string Name) known) ? known.Tag : code,
            LanguageName = languageName,
            // A Catholic Bible can count Esther and Daniel among the deuterocanonical books.
            Scope = books >= 66 || (books >= 64 && Number(field("DCbooks")) > 0) ? "Bible" : Number(field("OTbooks")) == 0 && books == 27 ? "New Testament" : "Part of the Bible",
            Licence = licence,
            LicenceUrl = url,
            Attribution = url is null ? null : copyright,
            Note = NotFreeInUnitedKingdom.Contains(id) ? UnitedKingdomNote
                : string.Equals(shortTitle, name, StringComparison.OrdinalIgnoreCase) || shortTitle.Length == 0 ? null : shortTitle,
            Format = BibleFileFormat.Usfx,
            Url = new Uri("https://ebible.org/Scriptures/" + id + "_usfx.zip"),
            Bytes = 0,
            Sha256 = null,
        };
    }

    private static bool IsTrue(string value) => string.Equals(value, "True", StringComparison.OrdinalIgnoreCase);

    private static int Number(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0;

    // One line, without direction marks and other invisible characters, except the joiners that some scripts need.
    private static string Clean(string value)
    {
        var text = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                if (text.Length > 0 && text[^1] != ' ')
                {
                    text.Append(' ');
                }
            }
            else if (char.GetUnicodeCategory(c) != UnicodeCategory.Format || c is '\u200c' or '\u200d')
            {
                text.Append(c);
            }

            if (text.Length == 300)
            {
                break;
            }
        }

        return text.ToString().TrimEnd();
    }

    // RFC 4180: quoted fields may hold commas, line breaks and doubled quotes.
    private static IEnumerable<List<string>> ReadCsv(TextReader reader)
    {
        var row = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;
        int next;
        while ((next = reader.Read()) >= 0)
        {
            char c = (char)next;
            if (quoted)
            {
                if (c != '"')
                {
                    field.Append(c);
                }
                else if (reader.Peek() == '"')
                {
                    reader.Read();
                    field.Append('"');
                }
                else
                {
                    quoted = false;
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c is ',' or '\n')
            {
                row.Add(field.ToString());
                field.Clear();
                if (c == '\n')
                {
                    yield return row;
                    row = [];
                }
            }
            else if (c != '\r')
            {
                field.Append(c);
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            yield return row;
        }
    }
}
