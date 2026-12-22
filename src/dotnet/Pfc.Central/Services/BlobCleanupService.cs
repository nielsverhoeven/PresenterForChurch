// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Central.Services;

/// <summary>Removes uploads that no item uses, every six hours while the server runs (the start does it once itself).</summary>
public sealed partial class BlobCleanupService(BlobStore blobs, TimeProvider time, ILogger<BlobCleanupService> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    /// <summary>An upload this young may still get its item.</summary>
    public static readonly TimeSpan Age = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await blobs.DeleteOrphansAsync(Age, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // The next round tries again; an exception leaving here would stop the host.
                    LogFailed(logger, ex);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The server stops.
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unused files could not be removed; tried again later.")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
