// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Bibles;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    // Let the running download end cleanly (temporary file removed, library untouched).
    e.Cancel = true;
    stop.Cancel();
};

try
{
    return await BiblesCli.RunAsync(args, Console.Out, Console.Error, cancellationToken: stop.Token).ConfigureAwait(false);
}
catch (OperationCanceledException)
{
    await Console.Error.WriteLineAsync("Stopped.").ConfigureAwait(false);
    return 1;
}
