// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Pfc.Central.Contracts;
using Pfc.Domain;

namespace Pfc.Central.Services;

/// <summary>What a Bible file says about itself.</summary>
public sealed record BibleFileInfo(string? Title, string Language, string? Rights, int VerseCount);

/// <summary>Streaming reader of Zefania XML Bibles. DTDs and external entities are refused.</summary>
public sealed class BibleFileReader(BlobStore blobs) : IDisposable
{
    private const int CachedFiles = 2;

    private readonly SemaphoreSlim _cacheLock = new(1, 1);
    private readonly List<(string Hash, ILookup<int, BibleVerse> Books)> _cache = [];

    /// <summary>Reads title, language, rights and verse count. Refuses a file that is not XML or has no verses (<c>invalid_payload</c>).</summary>
    public async Task<BibleFileInfo> InspectAsync(Stream xml, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xml);
        var header = new Header();
        int count = 0;
        await foreach (BibleVerse _ in ReadVersesAsync(xml, header, cancellationToken))
        {
            count++;
        }

        return count == 0
            ? throw new CentralException(ErrorCodes.InvalidPayload, "The file contains no verses; it is not a Zefania XML Bible.")
            : new BibleFileInfo(header.Title ?? header.Name, NormalizeLanguage(header.Language), header.Rights, count);
    }

    /// <summary>The verses of a reference in a stored Bible file, in order; empty when the file does not have them.</summary>
    public async Task<IReadOnlyList<BibleVerse>> ReadPassageAsync(string blobHash, BibleReference reference, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ILookup<int, BibleVerse> books = await LoadAsync(blobHash, cancellationToken);
        return [.. books[reference.Book].Where(v => reference.Contains(v.Chapter, v.Verse)).OrderBy(v => v.Chapter).ThenBy(v => v.Verse)];
    }

    public void Dispose() => _cacheLock.Dispose();

    private async Task<ILookup<int, BibleVerse>> LoadAsync(string hash, CancellationToken cancellationToken)
    {
        await _cacheLock.WaitAsync(cancellationToken);
        try
        {
            int index = _cache.FindIndex(c => c.Hash == hash);
            ILookup<int, BibleVerse> books;
            if (index >= 0)
            {
                books = _cache[index].Books;
                _cache.RemoveAt(index);
            }
            else
            {
                var verses = new List<BibleVerse>();
                try
                {
                    await using FileStream file = blobs.OpenRead(hash);
                    await foreach (BibleVerse verse in ReadVersesAsync(file, new Header(), cancellationToken))
                    {
                        verses.Add(verse);
                    }
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    throw new CentralException(ErrorCodes.BlobMissing, "The Bible file is not on the server.");
                }

                books = verses.ToLookup(v => v.Book);
            }

            _cache.Insert(0, (hash, books));
            if (_cache.Count > CachedFiles)
            {
                _cache.RemoveAt(CachedFiles);
            }

            return books;
        }
        finally
        {
            _cacheLock.Release();
        }
    }

    private static async IAsyncEnumerable<BibleVerse> ReadVersesAsync(Stream xml, Header header, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var settings = new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            CloseInput = false,
        };
        using XmlReader reader = XmlReader.Create(xml, settings);
        int book = 0;
        int bookOrder = 0;
        int chapter = 0;
        while (!reader.EOF)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BibleVerse? found = null;
            try
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    await reader.ReadAsync();
                    continue;
                }

                string local = reader.LocalName;
                if (Is(local, "XMLBIBLE"))
                {
                    header.Name = reader.GetAttribute("biblename");
                    await reader.ReadAsync();
                }
                else if (Is(local, "INFORMATION"))
                {
                    var info = (XElement)await XNode.ReadFromAsync(reader, cancellationToken);
                    header.Title = Child(info, "title");
                    header.Language = Child(info, "language");
                    header.Rights = Child(info, "rights");
                }
                else if (Is(local, "BIBLEBOOK"))
                {
                    bookOrder++;
                    book = Number(reader.GetAttribute("bnumber")) ?? bookOrder;
                    chapter = 0;
                    await reader.ReadAsync();
                }
                else if (Is(local, "CHAPTER"))
                {
                    chapter = Number(reader.GetAttribute("cnumber")) ?? chapter + 1;
                    await reader.ReadAsync();
                }
                else if (Is(local, "VERS"))
                {
                    int verse = Number(reader.GetAttribute("vnumber")) ?? 0;
                    string text = VerseText((XElement)await XNode.ReadFromAsync(reader, cancellationToken));
                    if (verse > 0 && book > 0 && chapter > 0 && text.Length > 0)
                    {
                        found = new BibleVerse(book, chapter, verse, text);
                    }
                }
                else
                {
                    await reader.ReadAsync();
                }
            }
            catch (XmlException ex)
            {
                throw new CentralException(ErrorCodes.InvalidPayload, $"The file is not a readable XML Bible (line {ex.LineNumber}).");
            }

            if (found is not null)
            {
                yield return found;
            }
        }
    }

    private static int? Number(string? value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : null;

    private static bool Is(string local, string expected) => string.Equals(local, expected, StringComparison.OrdinalIgnoreCase);

    private static string? Child(XElement parent, string name)
    {
        string? value = parent.Elements().FirstOrDefault(e => Is(e.Name.LocalName, name))?.Value.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static string VerseText(XElement verse)
    {
        var text = new StringBuilder();
        foreach (XText part in verse.DescendantNodes().OfType<XText>())
        {
            if (!part.Ancestors().Any(a => Is(a.Name.LocalName, "NOTE")))
            {
                text.Append(part.Value).Append(' ');
            }
        }

        return string.Join(' ', text.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    // The same mapping as the import of the application, so that both show the same language code.
    private static string NormalizeLanguage(string? language)
    {
        string l = (language ?? string.Empty).Trim().ToLowerInvariant();
        return l switch
        {
            "" => "en",
            "dut" or "nld" or "nl-nl" or "nl-be" or "dutch" or "nederlands" => "nl",
            "eng" or "english" => "en",
            "ger" or "deu" or "german" => "de",
            "fre" or "fra" or "french" => "fr",
            "spa" or "spanish" => "es",
            _ => l.Length > 2 && l[2] is '-' or '_' ? l[..2] : l,
        };
    }

    private sealed class Header
    {
        public string? Name { get; set; }
        public string? Title { get; set; }
        public string? Language { get; set; }
        public string? Rights { get; set; }
    }
}
