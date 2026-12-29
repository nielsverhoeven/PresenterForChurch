// SPDX-License-Identifier: GPL-3.0-only
using System.Data.Common;
using System.Globalization;
using Pfc.Storage;

namespace Pfc.Bibles;

/// <summary>Command line of <c>pfc-bibles</c>.</summary>
public static class BiblesCli
{
    private const string Usage = """
        pfc-bibles list [--source ebible] [--language <code>] [--library <file.db>]
        pfc-bibles install <id>... [--source ebible] --library <file.db>
        pfc-bibles install --all [--language <code>] --library <file.db> [--force]

          list                    show the catalogue: id, language, name, size, licence (and what is installed, with --library)
          install <id>...         download the named translations into the library (replaces a translation with that id)
          install --all           download every translation of the catalogue, or of one language with --language;
                                  translations that are already installed are skipped unless --force is given
          --source ebible         use the larger, live list of eBible.org instead of the built-in catalogue
                                  (needs the internet; --all then needs --language)
          --language <code>       language code such as nl, en, de, pt or pt-BR
          --library <file.db>     the PfC library (created when missing)

        Only texts in the public domain or under a free Creative Commons licence are in the catalogue. Every file is checked
        against the size and SHA-256 in the catalogue before it is stored; a file of eBible.org against the checksum and the
        licence statement that come with it.
        """;

    /// <summary>Runs the tool. Exit codes: 0 done, 1 one or more translations failed, 2 wrong usage.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, HttpClient? http = null,
        BibleCatalog? catalog = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        string? command = null;
        string? library = null;
        string? language = null;
        string? source = null;
        bool all = false;
        bool force = false;
        var ids = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string? Value()
            {
                if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    error.WriteLine($"Missing value for {a}.");
                    return null;
                }

                return args[++i];
            }

            switch (a)
            {
                case "--help" or "-h" or "-?":
                    output.WriteLine(Usage);
                    return 0;
                case "--all":
                    all = true;
                    break;
                case "--force":
                    force = true;
                    break;
                case "--library":
                    if ((library = Value()) is null) { return 2; }
                    break;
                case "--source":
                    if ((source = Value()) is null) { return 2; }
                    break;
                case "--language":
                    if ((language = Value()) is null) { return 2; }
                    break;
                default:
                    if (a.StartsWith('-'))
                    {
                        error.WriteLine($"Unknown argument: {a}");
                        return 2;
                    }

                    if (command is null)
                    {
                        command = a;
                    }
                    else
                    {
                        ids.Add(a);
                    }

                    break;
            }
        }

        if (source is not (null or "ebible") || (source is not null && command == "install" && all && language is null))
        {
            error.WriteLine(Usage);
            return 2;
        }

        using HttpClient? own = http is null ? BibleDownloader.CreateHttpClient() : null;
        HttpClient client = http ?? own!;
        if (source is not null && command is ("list" or "install"))
        {
            try
            {
                catalog = await EbibleCatalog.FetchAsync(client, cancellationToken).ConfigureAwait(false);
            }
            catch (BibleDownloadException ex)
            {
                error.WriteLine(ex.Message);
                return 1;
            }
        }

        catalog ??= BibleCatalog.Default;
        switch (command)
        {
            case "list" when ids.Count == 0 && !all && !force:
                try
                {
                    return await ListAsync(catalog, language, library, output, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is StorageException or DbException or IOException or UnauthorizedAccessException)
                {
                    error.WriteLine("The library could not be read: " + ex.Message);
                    return 1;
                }

            case "install" when library is not null && (all ? ids.Count == 0 : ids.Count > 0 && language is null):
                break;
            default:
                error.WriteLine(Usage);
                return 2;
        }

        var entries = new List<BibleCatalogEntry>();
        if (all)
        {
            entries.AddRange(language is null ? catalog.Translations : catalog.ForLanguage(language));
            if (entries.Count == 0)
            {
                error.WriteLine($"The catalogue has no translation for language '{language}'.");
                return 2;
            }
        }
        else
        {
            foreach (string id in ids)
            {
                if (catalog.Find(id) is not { } entry)
                {
                    error.WriteLine($"'{id}' is not in the catalogue. Run 'pfc-bibles list' for the ids.");
                    return 2;
                }

                if (!entries.Contains(entry))
                {
                    entries.Add(entry);
                }
            }
        }

        try
        {
            using LibraryDatabase db = await LibraryDatabase.OpenAsync(Path.GetFullPath(library), cancellationToken: cancellationToken).ConfigureAwait(false);
            var downloader = new BibleDownloader(db.Bibles, client);
            int failed = 0;
            foreach (BibleCatalogEntry entry in entries)
            {
                // Named translations are always fetched again; --all skips what is there unless --force.
                IReadOnlyList<BibleInstallResult> result = await downloader
                    .InstallManyAsync([entry], skipInstalled: all && !force, cancellationToken: cancellationToken).ConfigureAwait(false);
                BibleInstallResult r = result[0];
                if (r.Succeeded)
                {
                    long verses = await db.Bibles.CountVersesAsync(entry.Id, cancellationToken).ConfigureAwait(false);
                    output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{entry.Id,-8} installed  {verses,6} verses  {entry.Name} ({entry.Licence})"));
                }
                else
                {
                    failed++;
                    error.WriteLine($"{entry.Id,-8} FAILED     {r.Error}");
                }
            }

            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{entries.Count - failed} of {entries.Count} translations installed."));
            return failed == 0 ? 0 : 1;
        }
        catch (Exception ex) when (ex is StorageException or DbException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine("The library could not be opened: " + ex.Message);
            return 1;
        }
    }

    private static async Task<int> ListAsync(BibleCatalog catalog, string? language, string? library, TextWriter output, CancellationToken ct)
    {
        var installed = new HashSet<string>(StringComparer.Ordinal);
        if (library is not null && File.Exists(library))
        {
            using LibraryDatabase db = await LibraryDatabase.OpenAsync(Path.GetFullPath(library), cancellationToken: ct).ConfigureAwait(false);
            installed.UnionWith((await db.Bibles.ListAsync(ct).ConfigureAwait(false)).Select(b => b.TranslationId));
        }

        IReadOnlyList<BibleCatalogEntry> entries = language is null ? catalog.Translations : catalog.ForLanguage(language);
        foreach (BibleCatalogEntry e in entries)
        {
            string mark = installed.Contains(e.Id) ? "*" : " ";
            string size = e.Bytes == 0 ? "?" : (e.Bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture);
            output.WriteLine($"{mark} {e.Id,-8} {e.Language,-8} {size,5} MB  {e.Name} [{e.Scope}; {e.Licence}]");
        }

        BibleCatalogSource from = catalog.Source;
        string checkedOn = from.Revision.Length == 0 ? "the list of today"
            : $"revision {from.Revision[..Math.Min(12, from.Revision.Length)]}; licences checked on {from.LicencesCheckedOn}";
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{entries.Count} translations. Source: {from.Name}, {checkedOn}."));
        if (installed.Count > 0)
        {
            output.WriteLine("* = installed in the library");
        }

        return 0;
    }
}
