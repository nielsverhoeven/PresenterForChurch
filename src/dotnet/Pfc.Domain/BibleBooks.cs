// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;

namespace Pfc.Domain;

/// <summary>The 66 books of the Bible with English and Dutch names and abbreviations.</summary>
public static class BibleBooks
{
    // number|English|Dutch|extra aliases (for numbered books without the number)
    private static readonly string[] Table =
    [
        "1|Genesis|Genesis|gen,ge,gn",
        "2|Exodus|Exodus|ex,exo,exod",
        "3|Leviticus|Leviticus|lev,le,lv",
        "4|Numbers|Numeri|num,nu,numb,nm",
        "5|Deuteronomy|Deuteronomium|deut,dt,deu",
        "6|Joshua|Jozua|joz,jos,josh",
        "7|Judges|Richteren|richt,ri,judg,jdg,jg",
        "8|Ruth|Ruth|ru,rut,rth",
        "9|1 Samuel|1 Samuël|sam,sa,sm",
        "10|2 Samuel|2 Samuël|sam,sa,sm",
        "11|1 Kings|1 Koningen|kon,kgs,ki,kg",
        "12|2 Kings|2 Koningen|kon,kgs,ki,kg",
        "13|1 Chronicles|1 Kronieken|kron,kr,chron,chr,ch",
        "14|2 Chronicles|2 Kronieken|kron,kr,chron,chr,ch",
        "15|Ezra|Ezra|ezr",
        "16|Nehemiah|Nehemia|neh,ne",
        "17|Esther|Ester|est,es,esth",
        "18|Job|Job|jb",
        "19|Psalms|Psalmen|ps,psa,psalm,pss,psl",
        "20|Proverbs|Spreuken|spr,sp,prov,pr,prv",
        "21|Ecclesiastes|Prediker|pred,eccl,ecc,qoh",
        "22|Song of Solomon|Hooglied|hoogl,hgl,hl,song,sos,sng,songofsongs",
        "23|Isaiah|Jesaja|jes,js,isa,is",
        "24|Jeremiah|Jeremia|jer,je",
        "25|Lamentations|Klaagliederen|klaagl,klg,kl,lam,la",
        "26|Ezekiel|Ezechiël|ez,eze,ezek",
        "27|Daniel|Daniël|dan,da,dn",
        "28|Hosea|Hosea|hos,ho",
        "29|Joel|Joël|joe,jl",
        "30|Amos|Amos|am,amo",
        "31|Obadiah|Obadja|ob,obad,oba",
        "32|Jonah|Jona|jon,jnh",
        "33|Micah|Micha|mi,mic,mich",
        "34|Nahum|Nahum|nah,na",
        "35|Habakkuk|Habakuk|hab,hb",
        "36|Zephaniah|Zefanja|zef,zeph,zep",
        "37|Haggai|Haggai|hag,hg",
        "38|Zechariah|Zacharia|zach,zac,zech,zec",
        "39|Malachi|Maleachi|mal,ml",
        "40|Matthew|Matteüs|mat,matt,mt,mattheus",
        "41|Mark|Marcus|mar,mrk,mk,mc,marc,markus",
        "42|Luke|Lucas|luc,lu,lk,lc,luk",
        "43|John|Johannes|joh,jn,jhn",
        "44|Acts|Handelingen|hand,hnd,hd,act,ac",
        "45|Romans|Romeinen|rom,ro,rm",
        "46|1 Corinthians|1 Korintiërs|kor,cor,co,korinthe",
        "47|2 Corinthians|2 Korintiërs|kor,cor,co,korinthe",
        "48|Galatians|Galaten|gal,ga",
        "49|Ephesians|Efeziërs|ef,efe,efez,eph",
        "50|Philippians|Filippenzen|fil,flp,php,phil,filip",
        "51|Colossians|Kolossenzen|kol,col",
        "52|1 Thessalonians|1 Tessalonicenzen|tess,tes,thess,thes,th,ts",
        "53|2 Thessalonians|2 Tessalonicenzen|tess,tes,thess,thes,th,ts",
        "54|1 Timothy|1 Timoteüs|tim,ti,tm",
        "55|2 Timothy|2 Timoteüs|tim,ti,tm",
        "56|Titus|Titus|tit,tt",
        "57|Philemon|Filemon|filem,fm,phm,phlm,philem",
        "58|Hebrews|Hebreeën|heb,hebr,he",
        "59|James|Jakobus|jak,jk,jam,jas,jm",
        "60|1 Peter|1 Petrus|pet,pe,petr,pt",
        "61|2 Peter|2 Petrus|pet,pe,petr,pt",
        "62|1 John|1 Johannes|joh,jn,jhn,jo",
        "63|2 John|2 Johannes|joh,jn,jhn,jo",
        "64|3 John|3 Johannes|joh,jn,jhn,jo",
        "65|Jude|Judas|jud,jd",
        "66|Revelation|Openbaring|openb,op,rev,re,apoc,apocalyps",
    ];

    private static readonly string[] EnglishNames;
    private static readonly string[] DutchNames;
    private static readonly Dictionary<string, int> Lookup = new(StringComparer.Ordinal);

    static BibleBooks()
    {
        EnglishNames = new string[67];
        DutchNames = new string[67];
        foreach (string row in Table)
        {
            string[] p = row.Split('|');
            int number = int.Parse(p[0], CultureInfo.InvariantCulture);
            EnglishNames[number] = p[1];
            DutchNames[number] = p[2];
            string prefix = char.IsDigit(p[1][0]) ? p[1][0].ToString() : string.Empty;
            Register(Key(p[1]), number);
            Register(Key(p[2]), number);
            foreach (string alias in p[3].Split(','))
            {
                Register(prefix + alias, number);
            }
        }
    }

    /// <summary>Number of books (66).</summary>
    public const int Count = 66;

    /// <summary>Books with a single chapter: Obadiah, Philemon, 2 John, 3 John and Jude.</summary>
    public static bool IsSingleChapter(int book) => book is 31 or 57 or 63 or 64 or 65;

    /// <summary>Full name of a book in "nl" (Dutch) or any other language code (English).</summary>
    public static string Name(int book, string? language = "en")
    {
        if (book < 1 || book > Count)
        {
            throw new ArgumentOutOfRangeException(nameof(book));
        }

        return string.Equals(language, "nl", StringComparison.OrdinalIgnoreCase) ? DutchNames[book] : EnglishNames[book];
    }

    /// <summary>Finds a book by (abbreviated) Dutch or English name, e.g. "Joh", "1 Kor", "Psalms".</summary>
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

        return Lookup.TryGetValue(prefix + Key(rest), out book);
    }

    internal static readonly System.Text.RegularExpressions.Regex PrefixRegex = new(
        @"^(?<p>[1-3]\s*\.?\s*(?=\p{L})|(?:iii|ii|i)(?=[\s\.])\.?\s*|[1-3]e\s*\.?\s*(?=\p{L})|eerste\s+|tweede\s+|derde\s+|first\s+|second\s+|third\s+)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    internal static string NumeralToDigit(string p)
    {
        string s = new string(p.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        return s switch
        {
            "1" or "i" or "1e" or "eerste" or "first" => "1",
            "2" or "ii" or "2e" or "tweede" or "second" => "2",
            _ => "3",
        };
    }

    private static void Register(string key, int number) => Lookup.TryAdd(Key(key), number);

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

            sb.Append(char.ToLowerInvariant(c));
        }

        return sb.ToString();
    }
}
