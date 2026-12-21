// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using Pfc.Domain;

namespace Pfc.Storage;

/// <summary>
/// What a translation contains: per book the last verse number of every chapter. Lets the user interface offer books, chapters
/// and verses to click and check a reference without reading any text.
/// </summary>
public sealed class BibleOutline
{
    private readonly SortedDictionary<int, int[]> _books;

    internal BibleOutline(SortedDictionary<int, int[]> books) => _books = books;

    /// <summary>An outline without books.</summary>
    public static BibleOutline Empty { get; } = new([]);

    /// <summary>The book numbers (<see cref="BibleBooks"/>) the translation has verses for, in Bible order.</summary>
    public IReadOnlyCollection<int> Books => _books.Keys;

    /// <summary>True when the translation has the book.</summary>
    public bool HasBook(int book) => _books.ContainsKey(book);

    /// <summary>The highest chapter number of a book; 0 when the translation does not have the book.</summary>
    public int ChapterCount(int book) => _books.TryGetValue(book, out int[]? chapters) ? chapters.Length : 0;

    /// <summary>The highest verse number of a chapter; 0 when the translation does not have the chapter.</summary>
    public int LastVerse(int book, int chapter) =>
        _books.TryGetValue(book, out int[]? chapters) && chapter >= 1 && chapter <= chapters.Length ? chapters[chapter - 1] : 0;

    /// <summary>The book after (<paramref name="step"/> 1) or before (-1) a book that the translation has, or 0.</summary>
    public int NeighbourBook(int book, int step)
    {
        IEnumerable<int> candidates = step > 0 ? _books.Keys.Where(b => b > book) : _books.Keys.Where(b => b < book).Reverse();
        return candidates.FirstOrDefault();
    }
}

/// <summary>Bible translations: Zefania XML import, import of verse streams from other readers, and passage lookup.</summary>
public sealed class BibleRepository
{
    private readonly LibraryDatabase _db;

    internal BibleRepository(LibraryDatabase db) => _db = db;

    /// <summary>
    /// Imports a Zefania XML Bible (<c>XMLBIBLE/BIBLEBOOK[@bnumber]/CHAPTER[@cnumber]/VERS[@vnumber]</c>). An existing translation with the
    /// same id is replaced. The XML is streamed; verses are stored one row each in a clustered table.
    /// </summary>
    /// <param name="xml">The XML stream.</param>
    /// <param name="translationId">Id to store the translation under, e.g. "NBV21".</param>
    /// <param name="name">Display name; defaults to the title in the file.</param>
    /// <param name="language">Language code; defaults to the language in the file.</param>
    /// <param name="licenceNote">Licence or copyright note; defaults to the rights in the file.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public Task<Bible> ImportZefaniaAsync(Stream xml, string translationId, string? name = null, string? language = null,
        string? licenceNote = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentException.ThrowIfNullOrWhiteSpace(translationId);
        return _db.RunAsync(c => ImportZefania(c, xml, translationId.Trim(), name, language, licenceNote, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Stores a translation from a stream of verses (for readers of other formats, see <c>Pfc.Bibles</c>). An existing translation with
    /// the same id is replaced. Verses that occur more than once (a verse split over several fragments) are joined with a space.
    /// The sequence is enumerated on a background thread inside one transaction; nothing is stored when it throws or is empty.
    /// </summary>
    /// <param name="bible">Id, display name, language code and licence note to store.</param>
    /// <param name="verses">The verses; book numbers 1–66 (<see cref="BibleBooks"/>), chapter and verse from 1.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public Task<Bible> ImportVersesAsync(Bible bible, IEnumerable<BibleVerse> verses, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bible);
        ArgumentNullException.ThrowIfNull(verses);
        ArgumentException.ThrowIfNullOrWhiteSpace(bible.TranslationId);
        return _db.RunAsync(c => ImportVerses(c, bible, verses, cancellationToken), cancellationToken);
    }

    /// <summary>All installed translations.</summary>
    public Task<IReadOnlyList<Bible>> ListAsync(CancellationToken cancellationToken = default) =>
        _db.RunAsync<IReadOnlyList<Bible>>(c =>
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = "SELECT translation_id, name, language, licence_note FROM bible ORDER BY name COLLATE NOCASE";
            var list = new List<Bible>();
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(ReadBible(r));
            }

            return list;
        }, cancellationToken);

    /// <summary>One translation, or null.</summary>
    public Task<Bible?> GetAsync(string translationId, CancellationToken cancellationToken = default) =>
        _db.RunAsync(c => GetBible(c, translationId), cancellationToken);

    /// <summary>Deletes a translation with its verses.</summary>
    public Task<bool> DeleteAsync(string translationId, CancellationToken cancellationToken = default) =>
        _db.RunAsync(c => SongRepository.Exec(c, null, "DELETE FROM bible WHERE translation_id = $t", ("$t", translationId)) > 0, cancellationToken);

    /// <summary>Number of verses in a translation.</summary>
    public Task<long> CountVersesAsync(string translationId, CancellationToken cancellationToken = default) =>
        _db.RunAsync(c =>
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM bible_verse WHERE translation_id = $t";
            cmd.Parameters.AddWithValue("$t", translationId);
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }, cancellationToken);

    /// <summary>The books, chapters and last verse numbers of a translation; empty when it is not installed.</summary>
    public Task<BibleOutline> GetOutlineAsync(string translationId, CancellationToken cancellationToken = default) =>
        _db.RunAsync(c =>
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = "SELECT book, chapter, MAX(verse) FROM bible_verse WHERE translation_id = $t GROUP BY book, chapter ORDER BY book, chapter";
            cmd.Parameters.AddWithValue("$t", translationId);
            var books = new SortedDictionary<int, List<int>>();
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                int book = r.GetInt32(0);
                int chapter = r.GetInt32(1);
                // Only the 66 books PfC has names for; a file may number other books above them.
                if (book < 1 || book > BibleBooks.Count || chapter < 1 || chapter > 200)
                {
                    continue;
                }

                if (!books.TryGetValue(book, out List<int>? chapters))
                {
                    books[book] = chapters = [];
                }

                // A chapter that is missing in the file keeps 0 verses.
                while (chapters.Count < chapter)
                {
                    chapters.Add(0);
                }

                chapters[chapter - 1] = r.GetInt32(2);
            }

            var result = new SortedDictionary<int, int[]>();
            foreach ((int book, List<int> chapters) in books)
            {
                result[book] = [.. chapters];
            }

            return new BibleOutline(result);
        }, cancellationToken);

    /// <summary>The verses of a reference, or null when the translation is not installed.</summary>
    public Task<BiblePassage?> GetPassageAsync(string translationId, BibleReference reference, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return _db.RunAsync(c =>
        {
            Bible? bible = GetBible(c, translationId);
            if (bible is null)
            {
                return null;
            }

            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = "SELECT chapter, verse, text FROM bible_verse WHERE translation_id = $t AND book = $b AND chapter BETWEEN $c1 AND $c2 " +
                              "AND (chapter > $c1 OR verse >= $v1) AND (chapter < $c2 OR verse <= $v2) ORDER BY chapter, verse";
            cmd.Parameters.AddWithValue("$t", translationId);
            cmd.Parameters.AddWithValue("$b", reference.Book);
            cmd.Parameters.AddWithValue("$c1", reference.StartChapter);
            cmd.Parameters.AddWithValue("$c2", reference.EndChapter);
            cmd.Parameters.AddWithValue("$v1", reference.StartVerse);
            cmd.Parameters.AddWithValue("$v2", reference.EndVerse);
            var verses = new List<BibleVerse>();
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                verses.Add(new BibleVerse(reference.Book, r.GetInt32(0), r.GetInt32(1), r.GetString(2)));
            }

            return new BiblePassage(bible, reference, verses);
        }, cancellationToken);
    }

    private static Bible ReadBible(SqliteDataReader r) =>
        new(r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3));

    private static Bible? GetBible(SqliteConnection c, string translationId)
    {
        using SqliteCommand cmd = c.CreateCommand();
        cmd.CommandText = "SELECT translation_id, name, language, licence_note FROM bible WHERE translation_id = $t";
        cmd.Parameters.AddWithValue("$t", translationId);
        using SqliteDataReader r = cmd.ExecuteReader();
        return r.Read() ? ReadBible(r) : null;
    }

    private static Bible ImportZefania(SqliteConnection c, Stream xml, string id, string? name, string? language, string? licence, CancellationToken ct)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, IgnoreComments = true, IgnoreProcessingInstructions = true };
        using XmlReader reader = XmlReader.Create(xml, settings);
        using SqliteTransaction tx = c.BeginTransaction();
        SongRepository.Exec(c, tx, "DELETE FROM bible WHERE translation_id = $t", ("$t", id));

        string? fileTitle = null;
        string? fileLanguage = null;
        string? fileRights = null;
        string? fileName = null;
        int book = 0;
        int bookOrder = 0;
        int chapter = 0;
        long count = 0;
        bool headerWritten = false;

        using SqliteCommand insert = c.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = "INSERT OR REPLACE INTO bible_verse(translation_id, book, chapter, verse, text) VALUES($t, $b, $c, $v, $x)";
        SqliteParameter pB = insert.Parameters.Add("$b", SqliteType.Integer);
        SqliteParameter pC = insert.Parameters.Add("$c", SqliteType.Integer);
        SqliteParameter pV = insert.Parameters.Add("$v", SqliteType.Integer);
        SqliteParameter pX = insert.Parameters.Add("$x", SqliteType.Text);
        insert.Parameters.AddWithValue("$t", id);

        void WriteHeader()
        {
            if (headerWritten)
            {
                return;
            }

            headerWritten = true;
            string finalName = name ?? fileTitle ?? fileName ?? id;
            string finalLanguage = NormalizeLanguage(language ?? fileLanguage);
            SongRepository.Exec(c, tx, "INSERT INTO bible(translation_id, name, language, licence_note) VALUES($t, $n, $l, $x)",
                ("$t", id), ("$n", finalName), ("$l", finalLanguage), ("$x", licence ?? fileRights));
        }

        while (!reader.EOF)
        {
            ct.ThrowIfCancellationRequested();
            if (reader.NodeType != XmlNodeType.Element)
            {
                reader.Read();
                continue;
            }

            string local = reader.LocalName;
            if (Is(local, "XMLBIBLE"))
            {
                fileName = reader.GetAttribute("biblename");
                reader.Read();
            }
            else if (Is(local, "INFORMATION"))
            {
                var info = (XElement)XNode.ReadFrom(reader);
                fileTitle = Child(info, "title") ?? fileName;
                fileLanguage = Child(info, "language");
                fileRights = Child(info, "rights");
            }
            else if (Is(local, "BIBLEBOOK"))
            {
                bookOrder++;
                book = int.TryParse(reader.GetAttribute("bnumber"), NumberStyles.None, CultureInfo.InvariantCulture, out int bn) ? bn : bookOrder;
                reader.Read();
            }
            else if (Is(local, "CHAPTER"))
            {
                chapter = int.TryParse(reader.GetAttribute("cnumber"), NumberStyles.None, CultureInfo.InvariantCulture, out int cn) ? cn : chapter + 1;
                reader.Read();
            }
            else if (Is(local, "VERS"))
            {
                int.TryParse(reader.GetAttribute("vnumber"), NumberStyles.None, CultureInfo.InvariantCulture, out int vn);
                var el = (XElement)XNode.ReadFrom(reader);
                string text = VerseText(el);
                if (vn > 0 && book > 0 && chapter > 0 && text.Length > 0)
                {
                    WriteHeader();
                    pB.Value = book;
                    pC.Value = chapter;
                    pV.Value = vn;
                    pX.Value = text;
                    insert.ExecuteNonQuery();
                    count++;
                }
            }
            else
            {
                reader.Read();
            }
        }

        if (count == 0)
        {
            throw new StorageException("The file contains no verses; it is not a Zefania XML Bible.");
        }

        tx.Commit();
        return GetBible(c, id)!;
    }

    private static Bible ImportVerses(SqliteConnection c, Bible bible, IEnumerable<BibleVerse> verses, CancellationToken ct)
    {
        string id = bible.TranslationId.Trim();
        using SqliteTransaction tx = c.BeginTransaction();
        SongRepository.Exec(c, tx, "DELETE FROM bible WHERE translation_id = $t", ("$t", id));
        SongRepository.Exec(c, tx, "INSERT INTO bible(translation_id, name, language, licence_note) VALUES($t, $n, $l, $x)",
            ("$t", id), ("$n", string.IsNullOrWhiteSpace(bible.Name) ? id : bible.Name.Trim()), ("$l", NormalizeLanguage(bible.Language)),
            ("$x", bible.LicenceNote));

        using SqliteCommand insert = c.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = "INSERT INTO bible_verse(translation_id, book, chapter, verse, text) VALUES($t, $b, $c, $v, $x) " +
                             "ON CONFLICT(translation_id, book, chapter, verse) DO UPDATE SET text = text || ' ' || excluded.text";
        SqliteParameter pB = insert.Parameters.Add("$b", SqliteType.Integer);
        SqliteParameter pC = insert.Parameters.Add("$c", SqliteType.Integer);
        SqliteParameter pV = insert.Parameters.Add("$v", SqliteType.Integer);
        SqliteParameter pX = insert.Parameters.Add("$x", SqliteType.Text);
        insert.Parameters.AddWithValue("$t", id);
        long count = 0;
        foreach (BibleVerse v in verses)
        {
            ct.ThrowIfCancellationRequested();
            if (v is null || v.Book < 1 || v.Book > BibleBooks.Count || v.Chapter < 1 || v.Verse < 1 || string.IsNullOrWhiteSpace(v.Text))
            {
                continue;
            }

            pB.Value = v.Book;
            pC.Value = v.Chapter;
            pV.Value = v.Verse;
            pX.Value = v.Text.Trim();
            insert.ExecuteNonQuery();
            count++;
        }

        if (count == 0)
        {
            throw new StorageException("The translation contains no verses.");
        }

        tx.Commit();
        return GetBible(c, id)!;
    }

    private static bool Is(string local, string expected) => string.Equals(local, expected, StringComparison.OrdinalIgnoreCase);

    private static string? Child(XElement parent, string name)
    {
        string? v = parent.Elements().FirstOrDefault(e => Is(e.Name.LocalName, name))?.Value.Trim();
        return string.IsNullOrEmpty(v) ? null : v;
    }

    private static string VerseText(XElement verse)
    {
        var sb = new StringBuilder();
        foreach (XText t in verse.DescendantNodes().OfType<XText>())
        {
            if (t.Ancestors().Any(a => Is(a.Name.LocalName, "NOTE")))
            {
                continue;
            }

            sb.Append(t.Value).Append(' ');
        }

        // Collapse whitespace.
        var result = new StringBuilder(sb.Length);
        bool space = false;
        foreach (char ch in sb.ToString().Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                space = true;
                continue;
            }

            if (space && result.Length > 0)
            {
                result.Append(' ');
            }

            space = false;
            result.Append(ch);
        }

        return result.ToString();
    }

    private static string NormalizeLanguage(string? lang)
    {
        string l = (lang ?? string.Empty).Trim().ToLowerInvariant();
        return l switch
        {
            "" => "en",
            "dut" or "nld" or "nl-nl" or "nl-be" or "dutch" or "nederlands" => "nl",
            "eng" or "english" => "en",
            "ger" or "deu" or "german" or "deutsch" => "de",
            "fre" or "fra" or "french" or "français" or "francais" => "fr",
            "spa" or "spanish" => "es",
            _ => l.Length > 2 && l[2] is '-' or '_' ? l[..2] : l,
        };
    }
}
