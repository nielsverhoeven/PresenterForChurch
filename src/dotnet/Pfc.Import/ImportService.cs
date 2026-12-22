// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Import;

/// <summary>What to import and where to put it.</summary>
/// <param name="LegacyFolder">Folder containing Songs.db and SongWords.db.</param>
/// <param name="LibraryPath">PfC library file; required unless <paramref name="DryRun"/>.</param>
/// <param name="ReportPath">Markdown report file.</param>
/// <param name="OpenLyricsDirectory">Directory for OpenLyrics export.</param>
/// <param name="DryRun">Read and report, but do not write the library.</param>
/// <param name="Schedules">A schedule file, or a folder searched recursively for schedules; null = songs only.</param>
/// <param name="MediaDirectory">Where images of imported schedules are copied; default: a <c>media</c> folder next to the library.</param>
/// <param name="Language">Language of the report and its messages (<see cref="UiLanguages"/>); unknown codes mean English.</param>
public sealed record ImportOptions(string LegacyFolder, string? LibraryPath, string? ReportPath = null, string? OpenLyricsDirectory = null, bool DryRun = false,
    string? Schedules = null, string? MediaDirectory = null,
    string Language = "en");

/// <summary>A note about one song. Never contains lyric text.</summary>
public sealed record SongIssue(long RowId, string Title, string Message);

/// <summary>Counts and issues of one run.</summary>
public sealed record ImportResult
{
    /// <summary>Songs found in the legacy library.</summary>
    public int Total { get; init; }

    /// <summary>New songs written to the library.</summary>
    public int Created { get; init; }

    /// <summary>Existing songs (same legacy row) that were updated.</summary>
    public int Updated { get; init; }

    /// <summary>Songs that were not imported.</summary>
    public IReadOnlyList<SongIssue> NotImported { get; init; } = [];

    /// <summary>Songs that were imported with a warning.</summary>
    public IReadOnlyList<SongIssue> Warnings { get; init; } = [];

    /// <summary>The mapped songs (also set for a dry run).</summary>
    public IReadOnlyList<Song> Songs { get; init; } = [];

    /// <summary>Notes about the legacy database itself (missing columns, ...).</summary>
    public IReadOnlyList<string> SourceNotes { get; init; } = [];

    /// <summary>Songbook inferences: canonical name → number of songs.</summary>
    public IReadOnlyDictionary<string, int> InferredSongbooks { get; init; } = new Dictionary<string, int>();

    /// <summary>Unknown book words that were not accepted: word → count.</summary>
    public IReadOnlyDictionary<string, int> RejectedSongbookWords { get; init; } = new Dictionary<string, int>();

    /// <summary>Songs with at least one recognised section label.</summary>
    public int SongsWithLabels { get; init; }

    /// <summary>Songs without any recognised label (all blocks became verses).</summary>
    public int SongsWithoutLabels { get; init; }

    /// <summary>Repeated blocks merged into one section (kept as a repeat in the "Original" arrangement).</summary>
    public int RepeatsMerged { get; init; }

    /// <summary>Songs that got a CCLI number.</summary>
    public int WithCcli { get; init; }

    /// <summary>Songs with an administrator value that is not imported.</summary>
    public int AdministratorNotImported { get; init; }

    /// <summary>Whether this was a dry run.</summary>
    public bool DryRun { get; init; }

    /// <summary>Number of songs exported as OpenLyrics.</summary>
    public int Exported { get; init; }

    /// <summary>The folder the legacy databases were read from.</summary>
    public string DataFolder { get; init; } = string.Empty;

    /// <summary>The schedule part; null when no schedules were asked for.</summary>
    public ScheduleImportResult? Schedules { get; init; }
}

/// <summary>Imports the legacy song library.</summary>
public static class ImportService
{
    /// <summary>Source key prefix of imported songs.</summary>
    public const string SourcePrefix = "legacy:";

    /// <summary>Runs the import.</summary>
    public static async Task<ImportResult> RunAsync(ImportOptions options, TimeProvider? timeProvider = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        TimeProvider time = timeProvider ?? TimeProvider.System;
        if (!options.DryRun && string.IsNullOrWhiteSpace(options.LibraryPath))
        {
            throw new ArgumentException("A library path is required unless this is a dry run.", nameof(options));
        }

        string language = UiLanguages.Normalize(options.Language);
        string T(string key, params object?[] args) => ImportText.Format(key, language, args);
        LegacyLibrary legacy = LegacyReader.Read(options.LegacyFolder, language);
        var notImported = new List<SongIssue>();
        var warnings = new List<SongIssue>();
        var songs = new List<Song>();
        var candidates = new List<(int Index, SongbookCandidate Candidate)>();
        int withLabels = 0;
        int withoutLabels = 0;
        int merged = 0;
        int withCcli = 0;
        int admin = 0;

        foreach (LegacySong ls in legacy.Songs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var issues = new List<string>();
            string title = (ls.Title ?? string.Empty).Trim();
            string display = Truncate(title.Length == 0 ? T("Song.UntitledRow", ls.RowId) : title);
            if (!string.IsNullOrWhiteSpace(ls.Administrator))
            {
                admin++;
            }

            string[] texts = ls.WordsRtf.Select(w => RtfReader.ToPlainText(w)).Where(t => t.Length > 0).ToArray();
            string text = string.Join("\n\n", texts);
            if (title.Length == 0 && text.Length == 0)
            {
                notImported.Add(new SongIssue(ls.RowId, display, T("Song.EmptyRecord")));
                continue;
            }

            if (title.Length == 0)
            {
                title = T("Song.UntitledTitle", ls.RowId);
                issues.Add(T("Song.NoTitle"));
            }

            if (text.Length == 0)
            {
                issues.Add(T("Song.NoLyrics"));
            }

            if (ls.WordsRtf.Count > 1)
            {
                issues.Add(T("Song.RecordsJoined", ls.WordsRtf.Count));
            }

            ParsedLyrics parsed = LyricsParser.Parse(text);
            if (parsed.Sections.Count > 0)
            {
                if (parsed.LabelledBlocks > 0)
                {
                    withLabels++;
                }
                else
                {
                    withoutLabels++;
                }
            }

            merged += parsed.RepeatsMerged;
            string? ccli = NullIfEmpty(ls.ReferenceNumber);
            if (ccli == "0")
            {
                ccli = null;
            }

            if (ccli is not null && !ccli.All(char.IsAsciiDigit))
            {
                issues.Add(T("Song.CcliNotNumeric"));
            }

            string? vendor = NullIfEmpty(ls.VendorId);
            // Small vendor_id values are vendor codes of the legacy system, not song numbers; only a number that looks like a
            // song number (four digits or more) is worth a warning when it is not the CCLI number.
            if (vendor is not null && vendor.Length >= 4 && vendor.All(char.IsAsciiDigit) && vendor != ccli)
            {
                issues.Add(ccli is null
                    ? T("Song.VendorWithoutCcli", vendor)
                    : T("Song.VendorDiffers", vendor, ccli));
            }

            if (ccli is not null)
            {
                withCcli++;
            }

            var song = new Song
            {
                Title = title,
                Authors = SplitAuthors(ls.Author),
                Copyright = NullIfEmpty(ls.Copyright),
                CcliNumber = ccli,
                Sections = parsed.Sections,
                Arrangements = parsed.HasCustomOrder ? [new Arrangement("Original", parsed.Order)] : [],
                DefaultArrangement = parsed.HasCustomOrder ? "Original" : null,
                SourceKey = SourcePrefix + ls.RowId.ToString(CultureInfo.InvariantCulture),
            };
            if (SongbookInference.Extract(title) is { } cand)
            {
                candidates.Add((songs.Count, cand));
            }

            songs.Add(song);
            if (issues.Count > 0)
            {
                warnings.Add(new SongIssue(ls.RowId, Truncate(title), string.Join(" ", issues)));
            }
        }

        // Songbooks: known words are accepted; unknown words only when they occur often enough.
        Dictionary<string, int> wordCounts = candidates.Where(c => !c.Candidate.Known).GroupBy(c => c.Candidate.Word).ToDictionary(g => g.Key, g => g.Count());
        var inferred = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach ((int index, SongbookCandidate c) in candidates)
        {
            if (!c.Known && wordCounts[c.Word] < SongbookInference.MinimumUnknownCount)
            {
                continue;
            }

            songs[index] = songs[index] with { Songbook = c.Canonical, SongbookNumber = c.Number };
            inferred[c.Canonical] = inferred.GetValueOrDefault(c.Canonical) + 1;
        }

        Dictionary<string, int> rejected = wordCounts.Where(kv => kv.Value < SongbookInference.MinimumUnknownCount).ToDictionary(kv => kv.Key, kv => kv.Value);

        int created = 0;
        int updated = 0;
        ScheduleImportResult? schedules = null;
        if (!options.DryRun)
        {
            using LibraryDatabase db = await LibraryDatabase.OpenAsync(options.LibraryPath!, time, cancellationToken).ConfigureAwait(false);
            SongSaveResult[] results = await db.Songs.SaveManyAsync(songs, cancellationToken).ConfigureAwait(false);
            created = results.Count(r => r.Created);
            updated = results.Length - created;
            if (!string.IsNullOrWhiteSpace(options.Schedules))
            {
                string media = options.MediaDirectory ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.LibraryPath!)) ?? ".", ScheduleImport.DefaultMediaFolder);
                schedules = await ScheduleImport.RunAsync(options.Schedules, legacy, db, media, dryRun: false, language, cancellationToken).ConfigureAwait(false);
            }
        }
        else if (!string.IsNullOrWhiteSpace(options.Schedules))
        {
            schedules = await ScheduleImport.RunAsync(options.Schedules, legacy, null, null, dryRun: true, language, cancellationToken).ConfigureAwait(false);
        }

        int exported = 0;
        if (!string.IsNullOrWhiteSpace(options.OpenLyricsDirectory))
        {
            exported = await OpenLyricsExporter.ExportToDirectoryAsync(songs, options.OpenLyricsDirectory, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        }

        var result = new ImportResult
        {
            Total = legacy.Songs.Count,
            Created = created,
            Updated = updated,
            NotImported = notImported,
            Warnings = warnings,
            Songs = songs,
            SourceNotes = legacy.Notes,
            InferredSongbooks = inferred,
            RejectedSongbookWords = rejected,
            SongsWithLabels = withLabels,
            SongsWithoutLabels = withoutLabels,
            RepeatsMerged = merged,
            WithCcli = withCcli,
            AdministratorNotImported = admin,
            DryRun = options.DryRun,
            Exported = exported,
            DataFolder = legacy.DataFolder,
            Schedules = schedules,
        };

        if (!string.IsNullOrWhiteSpace(options.ReportPath))
        {
            string? dir = Path.GetDirectoryName(Path.GetFullPath(options.ReportPath));
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            await File.WriteAllTextAsync(options.ReportPath, ImportReport.Render(result, time.GetUtcNow(), language), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string Truncate(string s) => s.Length <= 80 ? s : s[..77] + "...";

    private static string[] SplitAuthors(string? author)
    {
        if (string.IsNullOrWhiteSpace(author))
        {
            return [];
        }

        return author.Split([';', '&', '/', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(a => a.Length > 0).ToArray();
    }
}

/// <summary>Renders the Markdown import report. The report lists titles and reasons only, never lyric text.</summary>
public static class ImportReport
{
    /// <summary>Renders the report in English.</summary>
    public static string Render(ImportResult r, DateTimeOffset generated) => Render(r, generated, UiLanguages.Default);

    /// <summary>Renders the report. The messages in <paramref name="r"/> are already in the language of the run.</summary>
    /// <param name="r">The result of the run.</param>
    /// <param name="generated">When the report was made.</param>
    /// <param name="language">Language of the headings and rows (<see cref="UiLanguages"/>); unknown codes mean English.</param>
    public static string Render(ImportResult r, DateTimeOffset generated, string language)
    {
        ArgumentNullException.ThrowIfNull(r);
        var sb = new StringBuilder();
        static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
        string T(string key, params object?[] args) => ImportText.Format(key, language, args);
        void Row(string key, int count) => sb.AppendLine($"| {T(key)} | {N(count)} |");
        sb.AppendLine(T("Report.Title")).AppendLine();
        sb.AppendLine(T("Report.Generated", generated.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)) + (r.DryRun ? T("Report.DryRunNote") : string.Empty)).AppendLine();
        sb.AppendLine(T("Report.NoLyrics")).AppendLine();
        sb.AppendLine("## " + T("Report.Summary")).AppendLine();
        sb.AppendLine($"| | {T("Report.Count")} |").AppendLine("|---|---|");
        Row("Report.SongsTotal", r.Total);
        if (r.DryRun)
        {
            Row("Report.WouldImport", r.Songs.Count);
        }
        else
        {
            Row("Report.Created", r.Created);
            Row("Report.Updated", r.Updated);
        }

        Row("Report.NotImported", r.NotImported.Count);
        Row("Report.WithWarning", r.Warnings.Count);
        Row("Report.WithCcli", r.WithCcli);
        Row("Report.WithLabels", r.SongsWithLabels);
        Row("Report.WithoutLabels", r.SongsWithoutLabels);
        Row("Report.RepeatsMerged", r.RepeatsMerged);
        Row("Report.Administrator", r.AdministratorNotImported);
        if (r.Exported > 0)
        {
            Row("Report.Exported", r.Exported);
        }

        sb.AppendLine().AppendLine("## " + T("Report.Songbooks")).AppendLine();
        if (r.InferredSongbooks.Count == 0)
        {
            sb.AppendLine(T("Report.None"));
        }
        else
        {
            foreach (KeyValuePair<string, int> kv in r.InferredSongbooks.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                sb.AppendLine("- " + T("Report.SongbookLine", kv.Key, N(kv.Value)));
            }
        }

        if (r.RejectedSongbookWords.Count > 0)
        {
            sb.AppendLine().AppendLine(T("Report.SongbooksRejected", N(SongbookInference.MinimumUnknownCount),
                string.Join(", ", r.RejectedSongbookWords.OrderBy(k => k.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key} ({N(kv.Value)})"))));
        }

        if (r.SourceNotes.Count > 0)
        {
            sb.AppendLine().AppendLine("## " + T("Report.SourceNotes")).AppendLine();
            foreach (string n in r.SourceNotes)
            {
                sb.AppendLine("- " + n);
            }
        }

        sb.AppendLine().AppendLine("## " + T("Report.SongsNotImported", N(r.NotImported.Count))).AppendLine();
        AppendIssues(sb, r.NotImported, language);
        sb.AppendLine().AppendLine("## " + T("Report.SongsWithWarning", N(r.Warnings.Count))).AppendLine();
        AppendIssues(sb, r.Warnings, language);
        if (r.Schedules is { } s)
        {
            AppendSchedules(sb, s, r.DryRun, language);
        }

        return sb.ToString();
    }

    private static void AppendSchedules(StringBuilder sb, ScheduleImportResult s, bool dryRun, string language)
    {
        static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
        string T(string key, params object?[] args) => ImportText.Format(key, language, args);
        void Row(string key, int count) => sb.AppendLine($"| {T(key)} | {N(count)} |");
        sb.AppendLine().AppendLine("## " + T("Report.Services")).AppendLine();
        if (dryRun)
        {
            sb.AppendLine(T("Report.ServicesDryRun")).AppendLine();
        }

        sb.AppendLine($"| | {T("Report.Count")} |").AppendLine("|---|---|");
        Row("Report.ScheduleFiles", s.Files);
        if (dryRun)
        {
            Row("Report.ServicesWouldImport", s.Services.Count);
        }
        else
        {
            Row("Report.ServicesCreated", s.Services.Count(x => x.Created));
            Row("Report.ServicesReplaced", s.Services.Count(x => !x.Created));
        }

        Row("Report.Unreadable", s.Unreadable.Count);
        Row("Report.OldFormat", s.OldFormat);
        foreach ((string kind, string key) in new[] { ("song", "Report.SongItems"), ("reading", "Report.Readings"), ("text", "Report.TextItems"), ("image", "Report.ImageItems") })
        {
            Row(key, s.ItemCounts.GetValueOrDefault(kind));
        }

        Row("Report.ItemsSkipped", s.ItemsSkipped);
        if (!dryRun)
        {
            Row("Report.ImagesCopied", s.ImagesCopied);
        }

        if (s.Unreadable.Count > 0)
        {
            sb.AppendLine().AppendLine("### " + T("Report.Unreadable")).AppendLine();
            foreach ((string file, string reason) in s.Unreadable)
            {
                sb.AppendLine(T("Report.FileLine", file, reason));
            }
        }

        sb.AppendLine().AppendLine("### " + T("Report.ItemNotes", N(s.Issues.Count))).AppendLine();
        if (s.Issues.Count == 0)
        {
            sb.AppendLine(T("Report.None"));
        }

        foreach (ScheduleIssue i in s.Issues)
        {
            sb.AppendLine(T("Report.ItemLine", i.Service.Replace('\n', ' '), i.Item.Replace('\n', ' '), i.Message));
        }
    }

    private static void AppendIssues(StringBuilder sb, IReadOnlyList<SongIssue> issues, string language)
    {
        if (issues.Count == 0)
        {
            sb.AppendLine(ImportText.Get("Report.None", language));
            return;
        }

        foreach (SongIssue i in issues)
        {
            sb.AppendLine(ImportText.Format("Report.SongLine", language, i.RowId.ToString(CultureInfo.InvariantCulture), i.Title.Replace('\n', ' '), i.Message));
        }
    }
}
