// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Pfc.Domain;

namespace Pfc.Storage;

/// <summary>One line of the CCLI report: a song and how often it was used in the period.</summary>
public sealed record UsageReportRow(string Title, string? CcliNumber, int Uses, DateTimeOffset FirstUsed, DateTimeOffset LastUsed);

/// <summary>CCLI usage log: a song is logged once per saved service when it first goes live.</summary>
public sealed class UsageRepository
{
    private readonly LibraryDatabase _db;

    internal UsageRepository(LibraryDatabase db) => _db = db;

    /// <summary>Logs a usage. Returns false when the song was already logged for that service.</summary>
    public Task<bool> LogAsync(SongUsage usage, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(usage);
        return _db.RunAsync(c =>
            SongRepository.Exec(c, null,
                "INSERT OR IGNORE INTO usage_log(song_id, title, ccli_number, service_id, used_at) VALUES($s, $t, $c, $v, $u)",
                ("$s", usage.SongId), ("$t", usage.Title), ("$c", usage.CcliNumber), ("$v", usage.ServiceId), ("$u", usage.At.ToUnixTimeMilliseconds())) > 0,
            cancellationToken);
    }

    /// <summary>Individual usage records in [from, to), oldest first.</summary>
    public Task<IReadOnlyList<SongUsage>> GetAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
        _db.RunAsync<IReadOnlyList<SongUsage>>(c =>
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = "SELECT song_id, title, ccli_number, service_id, used_at FROM usage_log WHERE used_at >= $f AND used_at < $t ORDER BY used_at, id";
            cmd.Parameters.AddWithValue("$f", from.ToUnixTimeMilliseconds());
            cmd.Parameters.AddWithValue("$t", to.ToUnixTimeMilliseconds());
            var list = new List<SongUsage>();
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new SongUsage(r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetInt64(3), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4))));
            }

            return list;
        }, cancellationToken);

    /// <summary>Usage per song in [from, to).</summary>
    public Task<IReadOnlyList<UsageReportRow>> GetReportAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
        _db.RunAsync<IReadOnlyList<UsageReportRow>>(c =>
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = "SELECT MAX(title), MAX(ccli_number), COUNT(*), MIN(used_at), MAX(used_at) FROM usage_log WHERE used_at >= $f AND used_at < $t " +
                              "GROUP BY song_id ORDER BY MAX(title) COLLATE NOCASE, song_id";
            cmd.Parameters.AddWithValue("$f", from.ToUnixTimeMilliseconds());
            cmd.Parameters.AddWithValue("$t", to.ToUnixTimeMilliseconds());
            var list = new List<UsageReportRow>();
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new UsageReportRow(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetInt32(2),
                    DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(3)), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4))));
            }

            return list;
        }, cancellationToken);

    /// <summary>
    /// The field separator a spreadsheet expects in <paramref name="culture"/>: <c>;</c> where the decimal separator is a comma
    /// (Dutch, German, French ... Excel then splits on <c>;</c> and shows a comma-separated file as one column), otherwise <c>,</c>.
    /// </summary>
    public static char SeparatorFor(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return culture.NumberFormat.NumberDecimalSeparator == "," ? ';' : ',';
    }

    /// <summary>
    /// Writes the CCLI report for [from, to) as CSV (RFC 4180 quoting, UTC dates): Title, CCLI song number, Uses, First used, Last used.
    /// Fields are separated by <paramref name="separator"/> (see <see cref="SeparatorFor"/>).
    /// </summary>
    public async Task WriteCsvAsync(DateTimeOffset from, DateTimeOffset to, TextWriter writer, char separator = ',', CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writer);
        IReadOnlyList<UsageReportRow> rows = await GetReportAsync(from, to, cancellationToken).ConfigureAwait(false);
        await writer.WriteAsync(FormatCsv(rows, separator)).ConfigureAwait(false);
        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Formats report rows as CSV text.</summary>
    public static string FormatCsv(IEnumerable<UsageReportRow> rows, char separator = ',')
    {
        ArgumentNullException.ThrowIfNull(rows);
        string sep = separator.ToString();
        var sb = new StringBuilder(string.Join(sep, "Title", "CCLI song number", "Uses", "First used (UTC)", "Last used (UTC)")).Append("\r\n");
        foreach (UsageReportRow r in rows)
        {
            sb.Append(Csv(r.Title, separator)).Append(separator).Append(Csv(r.CcliNumber ?? string.Empty, separator)).Append(separator)
              .Append(r.Uses.ToString(CultureInfo.InvariantCulture)).Append(separator)
              .Append(r.FirstUsed.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(separator)
              .Append(r.LastUsed.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append("\r\n");
        }

        return sb.ToString();
    }

    private static string Csv(string s, char separator) =>
        s.AsSpan().IndexOfAny(new[] { separator, '"', '\r', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : s;
}
