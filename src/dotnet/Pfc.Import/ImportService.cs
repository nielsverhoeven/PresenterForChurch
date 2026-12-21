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
public sealed record ImportOptions(string LegacyFolder, string? LibraryPath, string? ReportPath = null, string? OpenLyricsDirectory = null, bool DryRun = false,
    string? Schedules = null, string? MediaDirectory = null);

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

        LegacyLibrary legacy = LegacyReader.Read(options.LegacyFolder);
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
            string display = Truncate(title.Length == 0 ? $"(untitled #{ls.RowId})" : title);
            if (!string.IsNullOrWhiteSpace(ls.Administrator))
            {
                admin++;
            }

            string[] texts = ls.WordsRtf.Select(w => RtfReader.ToPlainText(w)).Where(t => t.Length > 0).ToArray();
            string text = string.Join("\n\n", texts);
            if (title.Length == 0 && text.Length == 0)
            {
                notImported.Add(new SongIssue(ls.RowId, display, "Empty record: no title and no lyrics."));
                continue;
            }

            if (title.Length == 0)
            {
                title = $"(untitled {ls.RowId})";
                issues.Add("No title; a placeholder title was used.");
            }

            if (text.Length == 0)
            {
                issues.Add("No lyrics text.");
            }

            if (ls.WordsRtf.Count > 1)
            {
                issues.Add($"{ls.WordsRtf.Count} lyric records were joined in order.");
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
                issues.Add("The CCLI number (reference_number) is not numeric; it was kept as it is.");
            }

            string? vendor = NullIfEmpty(ls.VendorId);
            // Small vendor_id values are vendor codes of the legacy system, not song numbers; only a number that looks like a
            // song number (four digits or more) is worth a warning when it is not the CCLI number.
            if (vendor is not null && vendor.Length >= 4 && vendor.All(char.IsAsciiDigit) && vendor != ccli)
            {
                issues.Add(ccli is null
                    ? $"vendor_id {vendor} is set but reference_number (CCLI) is empty; vendor_id was not used."
                    : $"vendor_id {vendor} differs from the CCLI number {ccli}; reference_number was used.");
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
                schedules = await ScheduleImport.RunAsync(options.Schedules, legacy, db, media, dryRun: false, cancellationToken).ConfigureAwait(false);
            }
        }
        else if (!string.IsNullOrWhiteSpace(options.Schedules))
        {
            schedules = await ScheduleImport.RunAsync(options.Schedules, legacy, null, null, dryRun: true, cancellationToken).ConfigureAwait(false);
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

            await File.WriteAllTextAsync(options.ReportPath, ImportReport.Render(result, time.GetUtcNow()), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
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
    /// <summary>Renders the report.</summary>
    public static string Render(ImportResult r, DateTimeOffset generated)
    {
        ArgumentNullException.ThrowIfNull(r);
        var sb = new StringBuilder();
        static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
        sb.AppendLine("# Legacy import report").AppendLine();
        sb.AppendLine($"Generated {generated.UtcDateTime:yyyy-MM-dd HH:mm} UTC" + (r.DryRun ? " — **dry run, nothing was written**" : string.Empty)).AppendLine();
        sb.AppendLine("This report lists song titles and reasons only. It contains no lyric text.").AppendLine();
        sb.AppendLine("## Summary").AppendLine();
        sb.AppendLine("| | Count |").AppendLine("|---|---|");
        sb.AppendLine($"| Songs in the legacy library | {N(r.Total)} |");
        sb.AppendLine(r.DryRun
            ? $"| Would be imported | {N(r.Songs.Count)} |"
            : $"| Imported (new) | {N(r.Created)} |");
        if (!r.DryRun)
        {
            sb.AppendLine($"| Updated (already imported before) | {N(r.Updated)} |");
        }

        sb.AppendLine($"| Not imported | {N(r.NotImported.Count)} |");
        sb.AppendLine($"| Imported with a warning | {N(r.Warnings.Count)} |");
        sb.AppendLine($"| With a CCLI number | {N(r.WithCcli)} |");
        sb.AppendLine($"| With recognised section labels | {N(r.SongsWithLabels)} |");
        sb.AppendLine($"| Without section labels (blocks became verses) | {N(r.SongsWithoutLabels)} |");
        sb.AppendLine($"| Repeated blocks merged (kept as arrangement \"Original\") | {N(r.RepeatsMerged)} |");
        sb.AppendLine($"| Administrator value present but not imported | {N(r.AdministratorNotImported)} |");
        if (r.Exported > 0)
        {
            sb.AppendLine($"| Exported as OpenLyrics | {N(r.Exported)} |");
        }

        sb.AppendLine().AppendLine("## Songbooks inferred from titles").AppendLine();
        if (r.InferredSongbooks.Count == 0)
        {
            sb.AppendLine("None.");
        }
        else
        {
            foreach (KeyValuePair<string, int> kv in r.InferredSongbooks.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                sb.AppendLine($"- {kv.Key}: {N(kv.Value)} songs");
            }
        }

        if (r.RejectedSongbookWords.Count > 0)
        {
            sb.AppendLine().AppendLine($"Not inferred (fewer than {N(SongbookInference.MinimumUnknownCount)} titles use the word): " +
                string.Join(", ", r.RejectedSongbookWords.OrderBy(k => k.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key} ({N(kv.Value)})")));
        }

        if (r.SourceNotes.Count > 0)
        {
            sb.AppendLine().AppendLine("## Notes about the legacy database").AppendLine();
            foreach (string n in r.SourceNotes)
            {
                sb.AppendLine("- " + n);
            }
        }

        sb.AppendLine().AppendLine($"## Songs not imported ({N(r.NotImported.Count)})").AppendLine();
        AppendIssues(sb, r.NotImported);
        sb.AppendLine().AppendLine($"## Songs imported with a warning ({N(r.Warnings.Count)})").AppendLine();
        AppendIssues(sb, r.Warnings);
        if (r.Schedules is { } s)
        {
            AppendSchedules(sb, s, r.DryRun);
        }

        return sb.ToString();
    }

    private static void AppendSchedules(StringBuilder sb, ScheduleImportResult s, bool dryRun)
    {
        static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
        sb.AppendLine().AppendLine("## Services").AppendLine();
        if (dryRun)
        {
            sb.AppendLine("A dry run does not open the PfC library: songs found in the legacy library count as linked, and every reading is counted as text slides because no Bible is known yet.").AppendLine();
        }

        sb.AppendLine("| | Count |").AppendLine("|---|---|");
        sb.AppendLine($"| Schedule files found | {N(s.Files)} |");
        sb.AppendLine(dryRun
            ? $"| Services that would be imported | {N(s.Services.Count)} |"
            : $"| Services imported (new) | {N(s.Services.Count(x => x.Created))} |");
        if (!dryRun)
        {
            sb.AppendLine($"| Services replaced (imported before) | {N(s.Services.Count(x => !x.Created))} |");
        }

        sb.AppendLine($"| Schedule files that could not be read | {N(s.Unreadable.Count)} |");
        sb.AppendLine($"| Schedules in the old format (not supported) | {N(s.OldFormat)} |");
        foreach ((string kind, string label) in new[] { ("song", "Song items"), ("reading", "Bible readings"), ("text", "Text slide items"), ("image", "Image items") })
        {
            sb.AppendLine($"| {label} | {N(s.ItemCounts.GetValueOrDefault(kind))} |");
        }

        sb.AppendLine($"| Items not imported | {N(s.ItemsSkipped)} |");
        if (!dryRun)
        {
            sb.AppendLine($"| Images copied | {N(s.ImagesCopied)} |");
        }

        if (s.Unreadable.Count > 0)
        {
            sb.AppendLine().AppendLine("### Schedule files that could not be read").AppendLine();
            foreach ((string file, string reason) in s.Unreadable)
            {
                sb.AppendLine($"- {file}: {reason}");
            }
        }

        sb.AppendLine().AppendLine($"### Service items with a note ({N(s.Issues.Count)})").AppendLine();
        if (s.Issues.Count == 0)
        {
            sb.AppendLine("None.");
        }

        foreach (ScheduleIssue i in s.Issues)
        {
            sb.AppendLine($"- {i.Service.Replace('\n', ' ')} — {i.Item.Replace('\n', ' ')}: {i.Message}");
        }
    }

    private static void AppendIssues(StringBuilder sb, IReadOnlyList<SongIssue> issues)
    {
        if (issues.Count == 0)
        {
            sb.AppendLine("None.");
            return;
        }

        foreach (SongIssue i in issues)
        {
            sb.AppendLine($"- legacy row {i.RowId.ToString(CultureInfo.InvariantCulture)} — {i.Title.Replace('\n', ' ')}: {i.Message}");
        }
    }
}
