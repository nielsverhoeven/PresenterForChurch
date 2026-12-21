// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Pfc.Domain;

namespace Pfc.Import;

/// <summary>Exports songs as OpenLyrics 0.9 XML.</summary>
public static class OpenLyricsExporter
{
    /// <summary>The OpenLyrics namespace.</summary>
    public static readonly XNamespace Ns = "http://openlyrics.info/namespace/2009/song";

    /// <summary>Builds the OpenLyrics document for one song. Only the default arrangement is exported as the verse order.</summary>
    public static XDocument Export(Song song, DateTimeOffset modified)
    {
        ArgumentNullException.ThrowIfNull(song);
        var props = new XElement(Ns + "properties", new XElement(Ns + "titles", new XElement(Ns + "title", song.Title)));
        if (song.Authors.Count > 0)
        {
            props.Add(new XElement(Ns + "authors", song.Authors.Select(a => new XElement(Ns + "author", a))));
        }

        if (!string.IsNullOrWhiteSpace(song.Copyright))
        {
            props.Add(new XElement(Ns + "copyright", song.Copyright));
        }

        if (!string.IsNullOrWhiteSpace(song.CcliNumber))
        {
            props.Add(new XElement(Ns + "ccliNo", song.CcliNumber));
        }

        if (!string.IsNullOrWhiteSpace(song.Songbook))
        {
            var sb = new XElement(Ns + "songbook", new XAttribute("name", song.Songbook));
            if (song.SongbookNumber is { } n)
            {
                sb.Add(new XAttribute("entry", n.ToString(CultureInfo.InvariantCulture)));
            }

            props.Add(new XElement(Ns + "songbooks", sb));
        }

        Dictionary<string, string> names = song.Sections.ToDictionary(s => s.Label, VerseName, StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<SongSection> ordered = song.ResolveSections(null);
        if (!ordered.Select(s => s.Label).SequenceEqual(song.Sections.Select(s => s.Label)))
        {
            props.Add(new XElement(Ns + "verseOrder", string.Join(' ', ordered.Select(s => names[s.Label]))));
        }

        var lyrics = new XElement(Ns + "lyrics");
        foreach (SongSection s in song.Sections)
        {
            var lines = new XElement(Ns + "lines");
            for (int i = 0; i < s.Lines.Count; i++)
            {
                if (i > 0)
                {
                    lines.Add(new XElement(Ns + "br"));
                }

                lines.Add(new XText(s.Lines[i]));
            }

            lyrics.Add(new XElement(Ns + "verse", new XAttribute("name", names[s.Label]), lines));
        }

        var root = new XElement(Ns + "song",
            new XAttribute("version", "0.9"),
            new XAttribute("createdIn", "Presenter for Church"),
            new XAttribute("modifiedIn", "pfc-import"),
            new XAttribute("modifiedDate", modified.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)),
            props, lyrics);
        return new XDocument(new XDeclaration("1.0", "UTF-8", null), root);
    }

    /// <summary>Writes one file per song into <paramref name="directory"/> and returns the number of files.</summary>
    public static async Task<int> ExportToDirectoryAsync(IEnumerable<Song> songs, string directory, DateTimeOffset modified, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(songs);
        Directory.CreateDirectory(directory);
        int index = 0;
        foreach (Song song in songs)
        {
            index++;
            string key = song.SourceKey is { } sk && sk.Contains(':', StringComparison.Ordinal) ? sk[(sk.IndexOf(':', StringComparison.Ordinal) + 1)..] : (song.Id > 0 ? song.Id : index).ToString(CultureInfo.InvariantCulture);
            string name = $"{Slug(key, 12)}-{Slug(song.Title, 60)}.xml";
            XDocument doc = Export(song, modified);
            var settings = new XmlWriterSettings { Async = true, Indent = true, Encoding = new UTF8Encoding(false) };
            await using var stream = File.Create(Path.Combine(directory, name));
            await using var writer = XmlWriter.Create(stream, settings);
            await doc.WriteToAsync(writer, cancellationToken).ConfigureAwait(false);
        }

        return index;
    }

    private static string VerseName(SongSection s) => s.Kind switch
    {
        SectionKind.Verse => "v" + Math.Max(1, s.Number).ToString(CultureInfo.InvariantCulture),
        SectionKind.Chorus => "c" + (s.Number > 1 ? s.Number.ToString(CultureInfo.InvariantCulture) : string.Empty),
        SectionKind.Bridge => "b" + (s.Number > 1 ? s.Number.ToString(CultureInfo.InvariantCulture) : string.Empty),
        SectionKind.PreChorus => "p" + (s.Number > 1 ? s.Number.ToString(CultureInfo.InvariantCulture) : string.Empty),
        SectionKind.Ending => "e" + (s.Number > 1 ? s.Number.ToString(CultureInfo.InvariantCulture) : string.Empty),
        SectionKind.Intro => "i" + (s.Number > 1 ? s.Number.ToString(CultureInfo.InvariantCulture) : string.Empty),
        _ => "o" + Math.Max(1, s.Number).ToString(CultureInfo.InvariantCulture),
    };

    private static string Slug(string s, int max)
    {
        var sb = new StringBuilder();
        foreach (char c in s.Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                sb.Append(c);
            }
            else if (c is ' ' or '-' or '_' && sb.Length > 0 && sb[^1] != '-')
            {
                sb.Append('-');
            }

            if (sb.Length >= max)
            {
                break;
            }
        }

        string r = sb.ToString().Trim('-');
        return r.Length == 0 ? "song" : r;
    }
}
