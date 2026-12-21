// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;

namespace Pfc.Domain;

/// <summary>The 66 books of the Bible with English, Dutch, German and French names and abbreviations.</summary>
public static class BibleBooks
{
    // number|English|Dutch|German|French|extra aliases (for numbered books without the number)
    private static readonly string[] Table =
    [
        "1|Genesis|Genesis|1. Mose|Genèse|gen,ge,gn,1mo,1mos",
        "2|Exodus|Exodus|2. Mose|Exode|ex,exo,exod,2mo,2mos",
        "3|Leviticus|Leviticus|3. Mose|Lévitique|lev,le,lv,3mo,3mos",
        "4|Numbers|Numeri|4. Mose|Nombres|num,nu,numb,nm,nb,nomb,4mo,4mos",
        "5|Deuteronomy|Deuteronomium|5. Mose|Deutéronome|deut,dt,deu,dtn,5mo,5mos",
        "6|Joshua|Jozua|Josua|Josué|joz,jos,josh",
        "7|Judges|Richteren|Richter|Juges|richt,ri,judg,jdg,jg,rich,juge",
        "8|Ruth|Ruth|Rut|Ruth|ru,rut,rth,rt",
        "9|1 Samuel|1 Samuël|1. Samuel|1 Samuel|sam,sa,sm,s",
        "10|2 Samuel|2 Samuël|2. Samuel|2 Samuel|sam,sa,sm,s",
        "11|1 Kings|1 Koningen|1. Könige|1 Rois|kon,kgs,ki,kg,konige,koenige,roi,rois,r",
        "12|2 Kings|2 Koningen|2. Könige|2 Rois|kon,kgs,ki,kg,konige,koenige,roi,rois,r",
        "13|1 Chronicles|1 Kronieken|1. Chronik|1 Chroniques|kron,kr,chron,chr,ch,chronik,chronicles,chroniques",
        "14|2 Chronicles|2 Kronieken|2. Chronik|2 Chroniques|kron,kr,chron,chr,ch,chronik,chronicles,chroniques",
        "15|Ezra|Ezra|Esra|Esdras|ezr,esr,esd",
        "16|Nehemiah|Nehemia|Nehemia|Néhémie|neh,ne",
        "17|Esther|Ester|Ester|Esther|est,es,esth",
        "18|Job|Job|Hiob|Job|jb,hi,hiob,ijob",
        "19|Psalms|Psalmen|Psalm|Psaumes|ps,psa,psalm,pss,psl,psaume",
        "20|Proverbs|Spreuken|Sprüche|Proverbes|spr,sp,prov,pr,prv,sprueche",
        "21|Ecclesiastes|Prediker|Prediger|Ecclésiaste|pred,eccl,ecc,qoh,koh,kohelet,qohelet,qo,ec",
        "22|Song of Solomon|Hooglied|Hoheslied|Cantique des cantiques|hoogl,hgl,hl,song,sos,sng,songofsongs,hld,hohelied,ct,cant,cantique,hoh,ca",
        "23|Isaiah|Jesaja|Jesaja|Ésaïe|jes,js,isa,is,esaie,esa,isaie",
        "24|Jeremiah|Jeremia|Jeremia|Jérémie|jer,je,jr",
        "25|Lamentations|Klaagliederen|Klagelieder|Lamentations|klaagl,klg,kl,lam,la,klgl,lm",
        "26|Ezekiel|Ezechiël|Hesekiel|Ézéchiel|ez,eze,ezek,hes,ezechiel,ezech",
        "27|Daniel|Daniël|Daniel|Daniel|dan,da,dn",
        "28|Hosea|Hosea|Hosea|Osée|hos,ho,os",
        "29|Joel|Joël|Joel|Joël|joe,jl",
        "30|Amos|Amos|Amos|Amos|am,amo",
        "31|Obadiah|Obadja|Obadja|Abdias|ob,obad,oba,abd,ab,obd",
        "32|Jonah|Jona|Jona|Jonas|jon,jnh,jona,jonas",
        "33|Micah|Micha|Micha|Michée|mi,mic,mich",
        "34|Nahum|Nahum|Nahum|Nahum|nah,na",
        "35|Habakkuk|Habakuk|Habakuk|Habacuc|hab,hb,ha",
        "36|Zephaniah|Zefanja|Zefanja|Sophonie|zef,zeph,zep,zephanja,so,soph",
        "37|Haggai|Haggai|Haggai|Aggée|hag,hg,agg,ag",
        "38|Zechariah|Zacharia|Sacharja|Zacharie|zach,zac,zech,zec,sach,za",
        "39|Malachi|Maleachi|Maleachi|Malachie|mal,ml",
        "40|Matthew|Matteüs|Matthäus|Matthieu|mat,matt,mt,mattheus,matthaeus,mth,matth",
        "41|Mark|Marcus|Markus|Marc|mar,mrk,mk,mc,marc,markus",
        "42|Luke|Lucas|Lukas|Luc|luc,lu,lk,lc,luk,lukas",
        "43|John|Johannes|Johannes|Jean|joh,jn,jhn,jean",
        "44|Acts|Handelingen|Apostelgeschichte|Actes|hand,hnd,hd,act,ac,apg,apostelgeschichte,actesdesapotres",
        "45|Romans|Romeinen|Römer|Romains|rom,ro,rm,roemer,roem",
        "46|1 Corinthians|1 Korintiërs|1. Korinther|1 Corinthiens|kor,cor,co,korinthe",
        "47|2 Corinthians|2 Korintiërs|2. Korinther|2 Corinthiens|kor,cor,co,korinthe",
        "48|Galatians|Galaten|Galater|Galates|gal,ga",
        "49|Ephesians|Efeziërs|Epheser|Éphésiens|ef,efe,efez,eph,ep",
        "50|Philippians|Filippenzen|Philipper|Philippiens|fil,flp,php,phil,filip,ph",
        "51|Colossians|Kolossenzen|Kolosser|Colossiens|kol,col",
        "52|1 Thessalonians|1 Tessalonicenzen|1. Thessalonicher|1 Thessaloniciens|tess,tes,thess,thes,th,ts,thessalonicher",
        "53|2 Thessalonians|2 Tessalonicenzen|2. Thessalonicher|2 Thessaloniciens|tess,tes,thess,thes,th,ts,thessalonicher",
        "54|1 Timothy|1 Timoteüs|1. Timotheus|1 Timothée|tim,ti,tm",
        "55|2 Timothy|2 Timoteüs|2. Timotheus|2 Timothée|tim,ti,tm",
        "56|Titus|Titus|Titus|Tite|tit,tt",
        "57|Philemon|Filemon|Philemon|Philémon|filem,fm,phm,phlm,philem",
        "58|Hebrews|Hebreeën|Hebräer|Hébreux|heb,hebr,he,hebraeer",
        "59|James|Jakobus|Jakobus|Jacques|jak,jk,jam,jas,jm,jc,jacq,jac,ja",
        "60|1 Peter|1 Petrus|1. Petrus|1 Pierre|pet,pe,petr,pt,pi,p",
        "61|2 Peter|2 Petrus|2. Petrus|2 Pierre|pet,pe,petr,pt,pi,p",
        "62|1 John|1 Johannes|1. Johannes|1 Jean|joh,jn,jhn,jo,je",
        "63|2 John|2 Johannes|2. Johannes|2 Jean|joh,jn,jhn,jo,je",
        "64|3 John|3 Johannes|3. Johannes|3 Jean|joh,jn,jhn,jo,je",
        "65|Jude|Judas|Judas|Jude|jud,jd",
        "66|Revelation|Openbaring|Offenbarung|Apocalypse|openb,op,rev,re,apoc,apocalyps,offb,off,ap,offenb,apk",
    ];

    /// <summary>Languages of the name columns of <see cref="Table"/>; the first one is the fallback.</summary>
    private static readonly string[] Languages = ["en", "nl", "de", "fr"];

    /// <summary>Names per language (order of <see cref="Languages"/>), then per book number.</summary>
    private static readonly string[][] Names = [.. Languages.Select(_ => new string[Count + 1])];

    private static readonly Dictionary<string, int> Lookup = new(StringComparer.Ordinal);

    static BibleBooks()
    {
        string[][] rows = [.. Table.Select(row => row.Split('|'))];

        // All full names first: an abbreviation never hides the name of another book.
        foreach (string[] p in rows)
        {
            int number = int.Parse(p[0], CultureInfo.InvariantCulture);
            for (int l = 0; l < Languages.Length; l++)
            {
                Names[l][number] = p[l + 1];
                Register(p[l + 1], number);
            }
        }

        foreach (string[] p in rows)
        {
            string prefix = char.IsDigit(p[1][0]) ? p[1][0].ToString() : string.Empty;
            foreach (string alias in p[^1].Split(','))
            {
                Register(prefix + alias, int.Parse(p[0], CultureInfo.InvariantCulture));
            }
        }
    }

    /// <summary>Number of books (66).</summary>
    public const int Count = 66;

    /// <summary>Books with a single chapter: Obadiah, Philemon, 2 John, 3 John and Jude.</summary>
    public static bool IsSingleChapter(int book) => book is 31 or 57 or 63 or 64 or 65;

    /// <summary>Full name of a book in "nl", "de" or "fr"; English for any other language code.</summary>
    public static string Name(int book, string? language = "en")
    {
        if (book < 1 || book > Count)
        {
            throw new ArgumentOutOfRangeException(nameof(book));
        }

        return Names[Math.Max(0, Array.FindIndex(Languages, l => string.Equals(l, language, StringComparison.OrdinalIgnoreCase)))][book];
    }

    /// <summary>Finds a book by (abbreviated) English, Dutch, German or French name, e.g. "Joh", "1 Kor", "Psalms", "5. Mose", "Jean".</summary>
    public static bool TryFind(string? text, out int book)
    {
        book = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string t = text.Trim();
        string prefix = string.Empty;
        string rest = t;
        System.Text.RegularExpressions.Match m = PrefixRegex.Match(t);
        if (m.Success)
        {
            prefix = NumeralToDigit(m.Groups["p"].Value);
            rest = t[m.Length..];
        }

        // "És" is Isaiah in French; without its accent "Es" is Esther.
        if (prefix.Length == 0 && rest.TrimEnd('.', ' ') is "És" or "és" or "ÉS")
        {
            book = 23;
            return true;
        }

        return Lookup.TryGetValue(prefix + Key(rest), out book);
    }

    internal static readonly System.Text.RegularExpressions.Regex PrefixRegex = new(
        @"^(?<p>[1-3](?:er|re|[èe]?me|e)(?:\s*\.\s*|\s+)(?=\p{L})|[1-5]\s*\.?\s*(?=\p{L})|(?:iii|ii|i)(?=[\s\.])\.?\s*|eerste\s+|tweede\s+|derde\s+|first\s+|second\s+|third\s+)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    internal static string NumeralToDigit(string p)
    {
        string s = new string(p.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        return s switch
        {
            "1" or "i" or "1e" or "1er" or "1re" or "eerste" or "first" => "1",
            "2" or "ii" or "2e" or "2eme" or "2ème" or "tweede" or "second" => "2",
            "4" or "5" => s, // 4. and 5. Mose
            _ => "3",
        };
    }

    private static void Register(string key, int number) => Lookup.TryAdd(Key(key), number);

    /// <summary>
    /// The base letter of the accented letters in the book names. Needed where the process runs without culture data
    /// (<c>InvariantGlobalization</c>): there <see cref="string.Normalize()"/> leaves these letters composed.
    /// </summary>
    private static char Unaccent(char c) => c switch
    {
        'à' or 'â' or 'ä' => 'a',
        'ç' => 'c',
        'é' or 'è' or 'ê' or 'ë' => 'e',
        'î' or 'ï' => 'i',
        'ô' or 'ö' => 'o',
        'ù' or 'û' or 'ü' => 'u',
        _ => c,
    };

    /// <summary>Lower-case, diacritics removed, dots and spaces removed.</summary>
    internal static string Key(string s)
    {
        string d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (char c in d)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark || c == '.' || char.IsWhiteSpace(c))
            {
                continue;
            }

            sb.Append(Unaccent(char.ToLowerInvariant(c)));
        }

        return sb.ToString();
    }
}
