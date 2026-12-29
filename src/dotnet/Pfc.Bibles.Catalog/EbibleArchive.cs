// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Pfc.Bibles;

/// <summary>
/// The zip file of a translation at eBible.org. Its size and checksum are not known beforehand, because the files are made again
/// every few weeks. Instead the archive must agree with itself and with the list: the text has the SHA-256 of the checksum file
/// next to it, and the licence statement next to it is the licence that the list gave.
/// </summary>
internal static partial class EbibleArchive
{
    private const string TextSuffix = "_usfx.xml";
    private const string ChecksumFile = "signature.txt.asc";
    private const string LicenceFile = "copr.htm";
    private const int MaxSmallFileBytes = 1024 * 1024;

    /// <summary>Upper bound for the text (the largest is about 20 MB), so that a small archive cannot fill the disk.</summary>
    internal const long MaxTextBytes = 128L * 1024 * 1024;

    /// <summary>Checks the archive and writes the text to <paramref name="target"/>.</summary>
    /// <exception cref="InvalidDataException">The archive is damaged or not what eBible.org publishes.</exception>
    /// <exception cref="BibleDownloadException">The checksum or the licence does not agree.</exception>
    public static void Extract(BibleCatalogEntry entry, string archive, string target, CancellationToken cancellationToken)
    {
        using ZipArchive zip = ZipFile.OpenRead(archive);
        ZipArchiveEntry[] texts = [.. zip.Entries.Where(e => e.FullName.EndsWith(TextSuffix, StringComparison.OrdinalIgnoreCase)).Take(2)];
        if (texts.Length != 1)
        {
            throw new InvalidDataException("the archive does not hold one Bible text");
        }

        if (!HasLicence(entry, ReadSmall(zip, LicenceFile)))
        {
            throw new BibleDownloadException(BibleDownloadError.Licence, entry.Name,
                $"{entry.Name} was not stored: its file does not state the licence that the list gives ({entry.Licence}).");
        }

        string expected = ChecksumOf(ReadSmall(zip, ChecksumFile), texts[0].FullName)
                          ?? throw new InvalidDataException("the archive holds no checksum for the text");
        if (!string.Equals(expected, Copy(texts[0], target, cancellationToken), StringComparison.OrdinalIgnoreCase))
        {
            throw new BibleDownloadException(BibleDownloadError.Mismatch, entry.Name, $"Downloading {entry.Name} failed: the text does not match its checksum.");
        }
    }

    /// <summary>True when the statement gives exactly the licence of the entry and no other one.</summary>
    internal static bool HasLicence(BibleCatalogEntry entry, string statement)
    {
        string[] licences = [.. LicenceLink().Matches(statement).Select(m => m.Groups[1].Value.ToLowerInvariant()).Distinct()];
        if (entry.IsPublicDomain)
        {
            return licences.Length == 0 && !Restriction().IsMatch(Tag().Replace(statement, " ")) && (statement.Contains("Public Domain", StringComparison.OrdinalIgnoreCase)
                                            || statement.Contains("creativecommons.org/publicdomain/", StringComparison.OrdinalIgnoreCase));
        }

        string wanted = entry.LicenceUrl!.Split("/licenses/")[1].TrimEnd('/'); // by/4.0 or by-sa/4.0
        return licences.Length == 1 && licences[0] == wanted.Split('/')[0]
               && statement.Contains("creativecommons.org/licenses/" + wanted, StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"creativecommons\.org/licenses/([a-z-]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LicenceLink();

    [GeneratedRegex("<[^>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex Tag();

    // Words that contradict a public-domain claim. Not "copyright" or "permission": free texts explain those words.
    [GeneratedRegex(@"all\s+rights\s+reserved|non-?\s?commercial|not\s+(in|under)\s+the\s+public\s+domain|used\s+(by|with)\s+permission",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Restriction();

    // Lines of the sha256sum tool: "<64 hex digits>  <file name>".
    private static string? ChecksumOf(string list, string file)
    {
        foreach (string line in list.Split('\n'))
        {
            string[] parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && parts[0].Length == 64 && parts[1].TrimStart('*') == file)
            {
                return parts[0];
            }
        }

        return null;
    }

    private static string ReadSmall(ZipArchive zip, string name)
    {
        ZipArchiveEntry entry = zip.GetEntry(name) ?? throw new InvalidDataException($"the archive holds no {name}");
        using Stream content = entry.Open();
        byte[] buffer = new byte[MaxSmallFileBytes + 1];
        int read = content.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return read > MaxSmallFileBytes ? throw new InvalidDataException($"{name} in the archive is too large") : Encoding.UTF8.GetString(buffer, 0, read);
    }

    private static string Copy(ZipArchiveEntry entry, string target, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using Stream content = entry.Open();
        using var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
        byte[] buffer = new byte[1 << 16];
        long total = 0;
        int read;
        while ((read = content.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            total += read;
            if (total > MaxTextBytes)
            {
                throw new InvalidDataException("the text in the archive is too large");
            }

            hash.AppendData(buffer, 0, read);
            file.Write(buffer, 0, read);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
