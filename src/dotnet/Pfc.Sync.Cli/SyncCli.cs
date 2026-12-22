// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Pfc.Storage;

namespace Pfc.Sync.Cli;

/// <summary>Command line of <c>pfc-sync</c>.</summary>
/// <param name="output">Results.</param>
/// <param name="error">Progress, prompts and failures.</param>
/// <param name="api">Creates the calls for a server address and a device token.</param>
/// <param name="environment">Reads an environment variable.</param>
/// <param name="askCode">Asks the person for the enrolment code; null when standard input is not interactive.</param>
internal sealed class SyncCli(
    TextWriter output,
    TextWriter error,
    Func<Uri, string?, ICentralApi> api,
    Func<string, string?> environment,
    Func<CancellationToken, Task<string?>>? askCode = null)
{
    public const string Usage = """
        pfc-sync status     --library <file.db>
        pfc-sync connect    --library <file.db> --server <https url> [--code <enrolment code>] [--name <device name>] [--create]
        pfc-sync sync       --library <file.db> [--push | --no-push] [--json]
        pfc-sync disconnect --library <file.db>
        pfc-sync --help | --version

          --library <file.db>   the PfC library; default: the environment variable PFC_LIBRARY
          --server <https url>  the central server, for example https://central.example.org
          --code <code>         enrolment code; better: set PFC_SYNC_CODE, or type it when asked (stays out of shell history)
          --name <name>         how the server shows this computer (default: the machine name)
          --create              create the library when it does not exist (connect only)
          --push, --no-push     store "send my changes" before the run (without either the stored setting is used)
          --json                print the report as JSON

        Exit codes: 0 done; 2 sync completed with skipped items or conflicts; 1 failed or wrong usage.
        """;

    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken = default)
    {
        CliOptions? options = CliOptions.Parse(args, environment, out string problem);
        if (options is null)
        {
            error.WriteLine(problem);
            error.WriteLine(Usage);
            return 1;
        }

        switch (options.Command)
        {
            case CliCommand.Help:
                output.WriteLine(Usage);
                return 0;
            case CliCommand.Version:
                Assembly assembly = typeof(SyncCli).Assembly;
                output.WriteLine("pfc-sync " + (assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? assembly.GetName().Version?.ToString(3)));
                return 0;
            default:
                break;
        }

        string? code = options.Code;
        try
        {
            bool exists = File.Exists(options.Library);
            if (!exists && !(options.Command == CliCommand.Connect && options.Create))
            {
                error.WriteLine("The library does not exist: " + options.Library
                    + (options.Command == CliCommand.Connect ? " (add --create to make a new one)" : string.Empty));
                return 1;
            }

            if (options.Command == CliCommand.Connect)
            {
                // Checked before anything is asked or created.
                if (!CentralUrl.TryNormalize(options.Server, out _))
                {
                    error.WriteLine("The address must start with https:// (http:// only for this computer).");
                    return 1;
                }

                if (code is null && askCode is not null)
                {
                    code = await askCode(cancellationToken).ConfigureAwait(false);
                }

                if (string.IsNullOrWhiteSpace(code))
                {
                    error.WriteLine($"No enrolment code: set {CliOptions.CodeVariable} or use --code.");
                    return 1;
                }
            }

            using LibraryDatabase db = await LibraryDatabase.OpenAsync(options.Library, cancellationToken: cancellationToken).ConfigureAwait(false);
            var engine = new SyncEngine(db, api);
            return options.Command switch
            {
                CliCommand.Status => await StatusAsync(db, engine, cancellationToken).ConfigureAwait(false),
                CliCommand.Connect => await ConnectAsync(engine, options, code!, cancellationToken).ConfigureAwait(false),
                CliCommand.Sync => await SyncAsync(engine, options, cancellationToken).ConfigureAwait(false),
                _ => await DisconnectAsync(engine, cancellationToken).ConfigureAwait(false),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            error.WriteLine("Cancelled.");
            return 1;
        }
        catch (Exception ex) when (ex is CentralApiException or ArgumentException or IOException or UnauthorizedAccessException
            or StorageException or Microsoft.Data.Sqlite.SqliteException or JsonException)
        {
            // A server could repeat the code in its message.
            string message = string.IsNullOrWhiteSpace(code) ? ex.Message : ex.Message.Replace(code.Trim(), "***", StringComparison.OrdinalIgnoreCase);
            error.WriteLine("Failed: " + ReportText.Clean(message));
            return 1;
        }
    }

    private async Task<int> StatusAsync(LibraryDatabase db, SyncEngine engine, CancellationToken cancellationToken)
    {
        SyncConnectionSettings settings = await engine.GetSettingsAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyDictionary<string, string> all = await db.Settings.GetAllAsync(cancellationToken).ConfigureAwait(false);
        long cursor = all.TryGetValue(SyncSettingKeys.Cursor, out string? c) && long.TryParse(c, NumberStyles.None, CultureInfo.InvariantCulture, out long n) ? n : 0;
        output.Write(ReportText.Status(settings, cursor));
        return 0;
    }

    private async Task<int> ConnectAsync(SyncEngine engine, CliOptions options, string code, CancellationToken cancellationToken)
    {
        await engine.ConnectAsync(options.Server!, code, options.DeviceName ?? Environment.MachineName, cancellationToken).ConfigureAwait(false);
        SyncConnectionSettings settings = await engine.GetSettingsAsync(cancellationToken).ConfigureAwait(false);
        output.WriteLine($"Connected to {ReportText.Clean(settings.ServerName ?? "the server")} ({settings.ServerUrl}). May write: {(settings.CanWrite ? "yes" : "no")}.");
        return 0;
    }

    private async Task<int> SyncAsync(SyncEngine engine, CliOptions options, CancellationToken cancellationToken)
    {
        SyncConnectionSettings before = await engine.GetSettingsAsync(cancellationToken).ConfigureAwait(false);
        if (options.Push is { } push && before.IsConnected)
        {
            await engine.SetPushAsync(push, cancellationToken).ConfigureAwait(false);
        }

        var progress = new ProgressPrinter(error);
        SyncReport report = await engine.SyncAsync(progress, cancellationToken).ConfigureAwait(false);
        progress.Finish();
        if (options.Push == true && report.Completed
            && !(await engine.GetSettingsAsync(cancellationToken).ConfigureAwait(false)).CanWrite)
        {
            error.WriteLine("The server does not let this computer write: nothing was sent.");
        }

        output.Write(options.Json ? ReportText.Json(report) + Environment.NewLine : ReportText.Report(report));
        return ReportText.ExitCode(report);
    }

    private async Task<int> DisconnectAsync(SyncEngine engine, CancellationToken cancellationToken)
    {
        await engine.DisconnectAsync(cancellationToken).ConfigureAwait(false);
        output.WriteLine("Disconnected. The library is unchanged.");
        return 0;
    }
}
