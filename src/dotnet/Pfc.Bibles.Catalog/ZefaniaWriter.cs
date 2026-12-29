// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using System.Xml;
using Pfc.Domain;

namespace Pfc.Bibles;

/// <summary>
/// Writes a translation as Zefania XML, the format in which the central server keeps Bibles and hands them to the computers.
/// The same verses always give the same bytes, so the file keeps its hash when a translation is downloaded again.
/// </summary>
public static class ZefaniaWriter
{
    /// <summary>
    /// Writes the verses in the order of the Bible. As in the library, a verse that comes in several parts is joined with a space
    /// and verses outside the 66 books are left out. Returns the number of verses.
    /// </summary>
    /// <exception cref="InvalidDataException">There are no verses.</exception>
    public static int Write(Stream output, Bible bible, IEnumerable<BibleVerse> verses, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(bible);
        ArgumentNullException.ThrowIfNull(verses);
        var texts = new SortedDictionary<(int Book, int Chapter, int Verse), string>();
        foreach (BibleVerse v in verses)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (v.Book < 1 || v.Book > BibleBooks.Count || v.Chapter < 1 || v.Verse < 1 || string.IsNullOrWhiteSpace(v.Text))
            {
                continue;
            }

            (int, int, int) key = (v.Book, v.Chapter, v.Verse);
            texts[key] = texts.TryGetValue(key, out string? first) ? first + " " + v.Text.Trim() : v.Text.Trim();
        }

        if (texts.Count == 0)
        {
            throw new InvalidDataException("The translation contains no verses.");
        }

        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true, NewLineChars = "\n", CloseOutput = false };
        using XmlWriter xml = XmlWriter.Create(output, settings);
        xml.WriteStartElement("XMLBIBLE");
        xml.WriteAttributeString("biblename", bible.Name);
        xml.WriteStartElement("INFORMATION");
        xml.WriteElementString("title", bible.Name);
        xml.WriteElementString("language", bible.Language);
        xml.WriteElementString("rights", bible.LicenceNote ?? string.Empty);
        xml.WriteElementString("identifier", bible.TranslationId);
        xml.WriteEndElement();

        (int book, int chapter) = (0, 0);
        foreach (((int Book, int Chapter, int Verse) at, string text) in texts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (at.Book != book || at.Chapter != chapter)
            {
                if (chapter > 0)
                {
                    xml.WriteEndElement();
                }

                if (at.Book != book)
                {
                    if (book > 0)
                    {
                        xml.WriteEndElement();
                    }

                    xml.WriteStartElement("BIBLEBOOK");
                    xml.WriteAttributeString("bnumber", Number(at.Book));
                    xml.WriteAttributeString("bname", BibleBooks.Name(at.Book, bible.Language));
                }

                xml.WriteStartElement("CHAPTER");
                xml.WriteAttributeString("cnumber", Number(at.Chapter));
                (book, chapter) = (at.Book, at.Chapter);
            }

            xml.WriteStartElement("VERS");
            xml.WriteAttributeString("vnumber", Number(at.Verse));
            xml.WriteString(text);
            xml.WriteEndElement();
        }

        xml.WriteEndDocument();
        return texts.Count;
    }

    private static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);
}
