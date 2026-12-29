// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Bibles;

/// <summary>Book identifiers of OSIS and USFX mapped to PfC book numbers 1–66. Other books (deuterocanonical, front matter) map to 0.</summary>
internal static class BookCodes
{
    // In canonical order, one pair per book: OSIS id, USFX/USFM id.
    private static readonly string[] Osis =
    [
        "Gen", "Exod", "Lev", "Num", "Deut", "Josh", "Judg", "Ruth", "1Sam", "2Sam", "1Kgs", "2Kgs", "1Chr", "2Chr", "Ezra", "Neh",
        "Esth", "Job", "Ps", "Prov", "Eccl", "Song", "Isa", "Jer", "Lam", "Ezek", "Dan", "Hos", "Joel", "Amos", "Obad", "Jonah", "Mic",
        "Nah", "Hab", "Zeph", "Hag", "Zech", "Mal", "Matt", "Mark", "Luke", "John", "Acts", "Rom", "1Cor", "2Cor", "Gal", "Eph", "Phil",
        "Col", "1Thess", "2Thess", "1Tim", "2Tim", "Titus", "Phlm", "Heb", "Jas", "1Pet", "2Pet", "1John", "2John", "3John", "Jude", "Rev",
    ];

    private static readonly string[] Usfx =
    [
        "GEN", "EXO", "LEV", "NUM", "DEU", "JOS", "JDG", "RUT", "1SA", "2SA", "1KI", "2KI", "1CH", "2CH", "EZR", "NEH",
        "EST", "JOB", "PSA", "PRO", "ECC", "SNG", "ISA", "JER", "LAM", "EZK", "DAN", "HOS", "JOL", "AMO", "OBA", "JON", "MIC",
        "NAM", "HAB", "ZEP", "HAG", "ZEC", "MAL", "MAT", "MRK", "LUK", "JHN", "ACT", "ROM", "1CO", "2CO", "GAL", "EPH", "PHP",
        "COL", "1TH", "2TH", "1TI", "2TI", "TIT", "PHM", "HEB", "JAS", "1PE", "2PE", "1JN", "2JN", "3JN", "JUD", "REV",
    ];

    private static readonly Dictionary<string, int> ByCode = Build();

    /// <summary>The PfC book number of an OSIS or USFX book id, or 0 when the book is not one of the 66.</summary>
    public static int Find(string? code) =>
        code is not null && ByCode.TryGetValue(code.Trim(), out int book) ? book : 0;

    private static Dictionary<string, int> Build()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Osis.Length; i++)
        {
            map[Osis[i]] = i + 1;
            map[Usfx[i]] = i + 1;
        }

        return map;
    }
}
