// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using System.Text.Json;
using Pfc.Central.Contracts;

namespace Pfc.Sync.Cli;

/// <summary>Text and JSON forms of what <c>pfc-sync</c> prints.</summary>
internal static class ReportText
{
    private static readonly JsonSerializerOptions Indented = new(CentralJson.Options) { WriteIndented = true };

    public static string Json(SyncReport report) => JsonSerializer.Serialize(report, Indented);

    /// <summary>0 clean, 2 completed with skipped items or conflicts, 1 failed.</summary>
    public static int ExitCode(SyncReport report) =>
        !report.Completed || report.Errors.Count > 0 ? 1 : report.Skipped.Count > 0 || report.Conflicts.Count > 0 ? 2 : 0;

    public static string Report(SyncReport report)
    {
        var text = new StringBuilder();
        text.AppendLine(report.Completed ? "Sync completed." : "Sync did not complete.");
        // Known kinds in the order they are applied, then any other.
        IEnumerable<string> kinds = ItemKinds.All.Where(report.Kinds.ContainsKey).Concat(report.Kinds.Keys.Except(ItemKinds.All).Order(StringComparer.Ordinal));
        foreach (string kind in kinds)
        {
            SyncCounts c = report.Of(kind);
            text.AppendLine(CultureInfo.InvariantCulture, $"  {Clean(kind)}: {c.Pulled} pulled, {c.Updated} updated, {c.Deleted} deleted, {c.Pushed} pushed");
        }

        if (report.Kinds.Count == 0)
        {
            text.AppendLine("  No changes.");
        }

        if (report.Conflicts.Count > 0)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"Conflicts ({report.Conflicts.Count}):");
            foreach (SyncConflict c in report.Conflicts)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"  {Clean(c.Kind)} \"{Clean(c.Name)}\": {Clean(c.Message)}");
            }
        }

        if (report.Skipped.Count > 0)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"Skipped ({report.Skipped.Count}):");
            foreach (SyncIssue s in report.Skipped)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"  {Clean(s.Kind)} \"{Clean(s.Name)}\": {Clean(s.Reason)}");
            }
        }

        if (report.Errors.Count > 0)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"Errors ({report.Errors.Count}):");
            foreach (string e in report.Errors)
            {
                text.AppendLine("  " + Clean(e));
            }
        }

        return text.ToString();
    }

    public static string Summary(SyncReport report) => string.Create(
        CultureInfo.InvariantCulture,
        $"{(report.Completed ? "completed" : "did not complete")}: {report.Pulled} pulled, {report.Updated} updated, {report.Deleted} deleted, {report.Pushed} pushed, {report.Conflicts.Count} conflicts, {report.Skipped.Count} skipped, {report.Errors.Count} errors");

    public static string Status(SyncConnectionSettings settings, long cursor)
    {
        var text = new StringBuilder();
        text.AppendLine("Connected: " + (settings.IsConnected ? "yes" : "no"));
        if (settings.IsConnected)
        {
            text.AppendLine("Server name: " + Clean(settings.ServerName ?? "unknown"));
            text.AppendLine("Server address: " + Clean(settings.ServerUrl!));
            text.AppendLine("May write: " + (settings.CanWrite ? "yes" : "no"));
            text.AppendLine(CultureInfo.InvariantCulture, $"Cursor: {cursor}");
            text.AppendLine("Last run: " + (settings.LastSyncAt is { } at
                ? at.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)
                : "never"));
            if (settings.LastReport is { } last)
            {
                text.AppendLine("Last result: " + Summary(last));
            }
        }

        return text.ToString();
    }

    /// <summary>Text from a server is printed without control characters (no terminal escape sequences).</summary>
    public static string Clean(string text) =>
        text.Any(char.IsControl) ? string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c)) : text;
}
