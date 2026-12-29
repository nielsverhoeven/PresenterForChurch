// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Runtime.InteropServices;
using Pfc.App;
using Pfc.Contracts;
using Pfc.Host;
using Pfc.Server;
using Pfc.Show;
using Pfc.Storage;

HostOptions options;
try
{
    options = HostOptions.Parse(args);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine($"{ex.Message}\n\n{HostOptions.Usage}");
    return 2;
}

if (options.Help)
{
    Console.WriteLine(HostOptions.Usage);
    return 0;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};
using PosixSignalRegistration sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx =>
{
    ctx.Cancel = true;
    cts.Cancel();
});

string? libraryPath = options.Library;
bool temporaryLibrary = false;
if (libraryPath is null && options.Demo)
{
    libraryPath = Path.Combine(Path.GetTempPath(), "pfc-host-demo-" + Guid.NewGuid().ToString("N"), "library.db");
    temporaryLibrary = true;
    Console.WriteLine($"--demo without --library: using a temporary library at {libraryPath}");
}

LibraryDatabase db;
try
{
    db = await LibraryBootstrap.OpenAsync(libraryPath, cts.Token);
}
catch (Exception ex) when (ex is StorageException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
{
    Console.Error.WriteLine($"The library could not be opened: {ex.Message}");
    return 1;
}

Console.WriteLine($"Library: {db.Path}");
if (options.Demo)
{
    DemoContent.SeedResult seeded = await DemoContent.SeedAsync(db, cts.Token);
    await db.Settings.SetAsync(AppSettings.LastServiceId, seeded.ServiceId.ToString(CultureInfo.InvariantCulture), cts.Token);
    Console.WriteLine($"Demo service loaded (service {seeded.ServiceId}, {seeded.SongIds.Count} songs, Bible '{DemoContent.BibleId}').");
}

bool autoApprove = options.ApproveAll || options.PairCode is not null;
if (options.PairCode is not null)
{
    Console.WriteLine($"TESTING ONLY: fixed pairing code {options.PairCode} (never expires, reusable); every device is approved. Do not use on a real network.");
}

if (autoApprove)
{
    Console.WriteLine($"WARNING: pairing protection is off (every device that knows the code is approved, no check code). Listening only on {options.Bind}.");
}

AppOutputSettings stored = await AppSettings.LoadOutputSettingsAsync(db, cts.Token);
var appOptions = new PfcApplicationOptions
{
    ExistingLibrary = db,
    EnableEngine = !options.NoEngine,
    EnableRemote = !options.NoRemote,
    // The host runs headless: a window opens only on request, whatever the desktop application stored in this library.
    OutputSettings = stored.WithScreen(Pfc.Engine.Client.OutputProfile.Stream, on: false).WithScreen(Pfc.Engine.Client.OutputProfile.Stage, on: false) with { Audience = stored.Audience with { ScreenEnabled = options.Screen } },
    AudienceScreenWindowed = options.Windowed,
    GatewayDryRun = options.DryRun,
    BindAddress = options.Bind,
    Port = options.Port,
    AdvertiseMdns = !options.NoMdns,
    FixedPairingCode = options.PairCode,
    AllowUnapprovedPairing = autoApprove,
    PairingApprover = autoApprove ? null : (request, ct) => ApproveAsync(request, ct),
    Log = line => Console.WriteLine($"{Stamp()} {line}"),
};

PfcApplication app = await PfcApplication.StartAsync(appOptions, cts.Token);
try
{
    app.Show.StateChanged += s =>
    {
        string live = s.Live is { } l ? $"{l.ItemTitle} [{l.Index + 1}/{l.Count}] {l.Label}" : "-";
        Console.WriteLine($"{Stamp()} show seq={s.Seq} live={live} blank={s.Blank} logo={s.Logo} by={s.LastOrigin.Kind}");
    };
    string last = string.Empty;
    app.StatusChanged += () => PrintStatus(app.Status, ref last);
    PrintStatus(app.Status, ref last, force: true);

    if (app.Server is { } server)
    {
        Console.WriteLine($"Remote server: https://{server.Endpoint} (SPKI {server.SpkiHash})");
        PairingOffer offer = app.BeginPairing(Roles.Remote);
        Console.WriteLine($"{Stamp()} pairing code {offer.Code} (expires {(offer.ExpiresAt == DateTimeOffset.MaxValue ? "never" : offer.ExpiresAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture))})");
        Console.WriteLine(offer.QrPayload);
        server.DevicePaired += d => Console.WriteLine($"{Stamp()} paired: {d.Name} ({d.Role})");
        server.ClientConnected += c => Console.WriteLine($"{Stamp()} connected: {c.DeviceName} ({c.Role})");
        server.ClientDisconnected += c => Console.WriteLine($"{Stamp()} disconnected: {c.DeviceName}");
        _ = Task.Run(() => RenewOffersAsync(app, offer, options.PairCode is not null, cts.Token), CancellationToken.None);
    }

    Console.WriteLine("Running. Press Ctrl+C to stop.");
    try
    {
        await Task.Delay(Timeout.Infinite, cts.Token);
    }
    catch (OperationCanceledException)
    {
        // Stopping.
    }

    Console.WriteLine("Stopping.");
}
finally
{
    await app.DisposeAsync();
    db.Dispose();
    if (temporaryLibrary)
    {
        try
        {
            Directory.Delete(Path.GetDirectoryName(libraryPath!)!, recursive: true);
        }
        catch (IOException)
        {
            // Left behind in the temp folder.
        }
    }
}

return 0;

static string Stamp() => DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);

static void PrintStatus(AppStatus status, ref string last, bool force = false)
{
    string text = $"engine={status.Engine.State}{(status.Engine.Message is null ? string.Empty : " (" + status.Engine.Message + ")")}; "
        + string.Join("; ", status.Outputs.Select(o => $"{o.Name}={o.State}{(o.Message is null ? string.Empty : " (" + o.Message + ")")}"))
        + $"; ndi {(status.Ndi.RuntimeAvailable ? "ok" : "runtime missing")}"
        + $"; remote {(status.Remote.Running ? "on " + status.Remote.Endpoint + ", " + status.Remote.ConnectedClients + " client(s)" : "off (" + status.Remote.Message + ")")}";
    if (force || text != last)
    {
        Console.WriteLine($"{Stamp()} status: {text}");
        last = text;
    }
}

static async Task RenewOffersAsync(PfcApplication app, PairingOffer first, bool fixedCode, CancellationToken ct)
{
    PairingOffer offer = first;
    try
    {
        while (!ct.IsCancellationRequested && !fixedCode && app.Server is not null)
        {
            TimeSpan wait = offer.ExpiresAt - DateTimeOffset.UtcNow;
            await Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, ct);
            offer = app.BeginPairing(Roles.Remote);
            Console.WriteLine($"{Stamp()} pairing code {offer.Code}");
        }
    }
    catch (OperationCanceledException)
    {
        // Stopping.
    }
    catch (InvalidOperationException)
    {
        // The server stopped.
    }
}

static async ValueTask<bool> ApproveAsync(PairingRequest request, CancellationToken ct)
{
    if (Console.IsInputRedirected)
    {
        Console.WriteLine($"{Stamp()} refused {request.DeviceName}: no terminal to ask on (start with --approve-all to allow every device)");
        return false;
    }

    Console.WriteLine($"{Stamp()} Pairing request from {request.RemoteAddress}: check code {request.CheckCode}" + (request.RequestsForCode > 1 ? $" (WARNING: {request.RequestsForCode} devices asked to pair with this code)" : string.Empty));
    Console.Write($"{Stamp()} Allow \"{request.DeviceName}\" ({request.Platform}) as {request.Role}? Only if the phone shows the same check code. [y/N] (60 s) ");
    try
    {
        string? answer = await Console.In.ReadLineAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(60), ct);
        bool allow = answer?.Trim().StartsWith('y') == true || answer?.Trim().StartsWith('Y') == true;
        Console.WriteLine(allow ? "allowed" : "denied");
        return allow;
    }
    catch (TimeoutException)
    {
        Console.WriteLine("no answer");
        throw;
    }
    catch (OperationCanceledException)
    {
        Console.WriteLine("denied (stopping)");
        return false;
    }
}
