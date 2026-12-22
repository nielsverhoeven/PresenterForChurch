// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Pfc.Domain;

namespace Pfc.Import;

/// <summary>Command line of <c>pfc-import</c>.</summary>
public static class ImportCli
{
    private const string Usage = """
        pfc-import --legacy-data <folder> --library <file.db> [--schedules <folder|file>] [--media-dir <dir>]
                   [--report <file.md>] [--export-openlyrics <dir>] [--dry-run] [--language <en|nl|de|fr>]

          --legacy-data <folder>       the legacy data: the folder with Songs.db and SongWords.db, or any folder above the
                                       legacy profile folders (the newest data folder outside backups is used); read-only
          --library <file.db>          the PfC library to write the songs into (created when missing)
          --report <file.md>           write a Markdown report (titles and reasons only, never lyrics)
          --schedules <folder|file>    also import legacy schedules (.ewsx) as services: one file, or every schedule below a folder
          --media-dir <dir>            where images of imported schedules are copied (default: "media" next to the library)
          --export-openlyrics <dir>    also write one OpenLyrics 0.9 XML file per song
          --dry-run                    read and report only; the library is not written (--library is then optional)
          --language <en|nl|de|fr>     language of the report and its messages (default: en)

        Re-running is safe: songs are matched by their legacy row and updated in place, services by name and date.
        """;

    /// <summary>Runs the tool. Exit codes: 0 done, 1 failed, 2 wrong usage.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, TimeProvider? time = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        string? legacy = null;
        string? library = null;
        string? report = null;
        string? export = null;
        string? schedules = null;
        string? media = null;
        string language = UiLanguages.Default;
        bool dry = false;
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string? Value()
            {
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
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
                case "--dry-run":
                    dry = true;
                    break;
                case "--language":
                    if (Value() is not { } code) { return 2; }
                    if (UiLanguages.All.All(l => l.Code != code))
                    {
                        error.WriteLine($"Unsupported language: {code}");
                        error.WriteLine(Usage);
                        return 2;
                    }

                    language = code;
                    break;
                case "--legacy-data":
                    if ((legacy = Value()) is null) { return 2; }
                    break;
                case "--library":
                    if ((library = Value()) is null) { return 2; }
                    break;
                case "--report":
                    if ((report = Value()) is null) { return 2; }
                    break;
                case "--schedules":
                    if ((schedules = Value()) is null) { return 2; }
                    break;
                case "--media-dir":
                    if ((media = Value()) is null) { return 2; }
                    break;
                case "--export-openlyrics":
                    if ((export = Value()) is null) { return 2; }
                    break;
                default:
                    error.WriteLine($"Unknown argument: {a}");
                    error.WriteLine(Usage);
                    return 2;
            }
        }

        if (legacy is null || (library is null && !dry))
        {
            error.WriteLine("--legacy-data is required, and --library unless --dry-run is given.");
            error.WriteLine(Usage);
            return 2;
        }

        try
        {
            ImportResult r = await ImportService.RunAsync(new ImportOptions(legacy, library, report, export, dry, schedules, media, language), time, cancellationToken).ConfigureAwait(false);
            string n(int v) => v.ToString(CultureInfo.InvariantCulture);
            output.WriteLine(dry
                ? $"Dry run: {n(r.Total)} songs read, {n(r.Songs.Count)} would be imported, {n(r.NotImported.Count)} not importable, {n(r.Warnings.Count)} with warnings."
                : $"Imported {n(r.Created)} new and updated {n(r.Updated)} songs of {n(r.Total)}; {n(r.NotImported.Count)} not imported, {n(r.Warnings.Count)} with warnings.");
            if (r.Schedules is { } sr)
            {
                output.WriteLine(dry
                    ? $"Dry run: {n(sr.Files)} schedules read, {n(sr.Services.Count)} services would be imported, {n(sr.ItemsSkipped)} items not importable, {n(sr.Issues.Count)} item notes."
                    : $"Imported {n(sr.Services.Count(x => x.Created))} new and replaced {n(sr.Services.Count(x => !x.Created))} services of {n(sr.Files)} schedules; {n(sr.ItemsSkipped)} items not imported, {n(sr.Issues.Count)} item notes.");
            }

            if (report is not null)
            {
                output.WriteLine("Report: " + report);
            }

            if (r.Exported > 0)
            {
                output.WriteLine($"Exported {n(r.Exported)} OpenLyrics files to {export}.");
            }

            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or Microsoft.Data.Sqlite.SqliteException or Pfc.Storage.StorageException or UnauthorizedAccessException)
        {
            error.WriteLine("Import failed: " + ex.Message);
            return 1;
        }
    }
}
