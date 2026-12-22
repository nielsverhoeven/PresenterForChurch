// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using Pfc.Sync;
using Pfc.Sync.Cli;

using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};

using var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) };
var cli = new SyncCli(
    Console.Out,
    Console.Error,
    (url, token) => new CentralClient(new HttpClient(handler, disposeHandler: false), url, token),
    Environment.GetEnvironmentVariable,
    Console.IsInputRedirected ? null : AskCodeAsync);
return await cli.RunAsync(args, cancel.Token).ConfigureAwait(false);

// Reads the code without showing it; polls so that Ctrl+C is noticed.
static async Task<string?> AskCodeAsync(CancellationToken cancellationToken)
{
    await Console.Error.WriteAsync("Enrolment code: ").ConfigureAwait(false);
    var code = new StringBuilder();
    while (true)
    {
        while (!Console.KeyAvailable)
        {
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }

        ConsoleKeyInfo key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
        {
            await Console.Error.WriteLineAsync().ConfigureAwait(false);
            return code.ToString();
        }

        if (key.Key == ConsoleKey.Backspace)
        {
            code.Length = Math.Max(0, code.Length - 1);
        }
        else if (!char.IsControl(key.KeyChar))
        {
            code.Append(key.KeyChar);
        }
    }
}
