// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Net;
using Pfc.Contracts;
using Pfc.Server;
using Pfc.Server.Simulator;
using Pfc.Show;

// Simulator of the PfC remote-control server: real server, in-memory devices, demo service, no engine.
const string Usage = """
    Pfc.Server.Simulator - runs the remote-control server against a demo service (no engine)

      --bind <ip>          address to listen on (default 127.0.0.1; use your LAN address for a phone)
      --port <n>           port (default 47800)
      --name <text>        server display name (default "PfC Simulator")
      --pair-code <6 digits>  SIMULATOR ONLY: fixed pairing code that never expires and can be reused
      --print-qr           print the pairing URI (pfc://pair?...) for a QR generator
      --data-dir <path>    where the certificate is kept (default: temp folder)
      --mdns               advertise _pfc._tcp via mDNS on the bind address
      --role <role>        role of paired devices: remote, operator, stage-viewer (default remote)
    """;

string bind = "127.0.0.1";
int port = RemoteServerOptions.DefaultPort;
string name = "PfC Simulator";
string? fixedCode = null;
bool printQr = false;
bool mdns = false;
string role = Roles.Remote;
string dataDir = Path.Combine(Path.GetTempPath(), "pfc-simulator");
for (int i = 0; i < args.Length; i++)
{
    string a = args[i];
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value for {a}");
    switch (a)
    {
        case "--bind": bind = Next(); break;
        case "--port": port = int.Parse(Next(), CultureInfo.InvariantCulture); break;
        case "--name": name = Next(); break;
        case "--pair-code": fixedCode = Next(); break;
        case "--print-qr": printQr = true; break;
        case "--mdns": mdns = true; break;
        case "--data-dir": dataDir = Next(); break;
        case "--role": role = Next(); break;
        case "-h" or "--help": Console.WriteLine(Usage); return 0;
        default: Console.Error.WriteLine($"Unknown option {a}\n\n{Usage}"); return 2;
    }
}

if (fixedCode is not null && !PairingProof.IsValidCode(fixedCode))
{
    Console.Error.WriteLine("--pair-code must be exactly six digits.");
    return 2;
}

if (!IPAddress.TryParse(bind, out IPAddress? bindAddress) || !Roles.IsValid(role))
{
    Console.Error.WriteLine("Invalid --bind or --role.");
    return 2;
}

using var show = new ShowController();
show.Execute(new ServiceLoad(DemoService.Create()), CommandOrigin.System);
show.StateChanged += s =>
{
    string live = s.Live is { } l ? $"{l.ItemTitle} [{l.Index + 1}/{l.Count}] {l.Label}" : "-";
    Console.WriteLine($"{Stamp()} state seq={s.Seq} live={live} blank={s.Blank} logo={s.Logo} by={s.LastOrigin.Kind}");
};

var options = new RemoteServerOptions
{
    BindAddress = bindAddress,
    Port = port,
    ServerName = name,
    DataDirectory = dataDir,
    FixedPairingCode = fixedCode,
    AllowUnapprovedPairing = true, // a test tool: every device that knows the code pairs, without an operator
    Advertiser = mdns ? new MdnsServiceAdvertiser() : NullServiceAdvertiser.Instance,
};
await using var server = new RemoteServer(options, show, new InMemoryRemoteDeviceStore());
server.DevicePaired += d => Console.WriteLine($"{Stamp()} paired: {d.Name} ({d.Role})");
server.ClientConnected += c => Console.WriteLine($"{Stamp()} connected: {c.DeviceName} ({c.Role})");
server.ClientDisconnected += c => Console.WriteLine($"{Stamp()} disconnected: {c.DeviceName}");
server.CommandHandled += c => Console.WriteLine($"{Stamp()} command {c.Command} from {c.DeviceName}: {c.Status}{(c.Error is null ? string.Empty : " " + c.Error)} seq={c.Seq}");
Console.WriteLine($"{Stamp()} WARNING: simulator without operator approval: every device that knows the code pairs. Use on a trusted network only.");
await server.StartAsync();

Console.WriteLine($"Listening on https://{server.Endpoint} (WSS at {ApiPaths.WebSocket}); SPKI {server.SpkiHash}");
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
if (fixedCode is not null)
{
    Console.WriteLine($"SIMULATOR ONLY: fixed pairing code {fixedCode} (never expires, reusable)");
}

PairingOffer offer = server.BeginPairing(role);
Report(offer);
try
{
    while (!cts.IsCancellationRequested)
    {
        if (fixedCode is null)
        {
            TimeSpan wait = offer.ExpiresAt - DateTimeOffset.UtcNow;
            await Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, cts.Token);
            offer = server.BeginPairing(role);
            Report(offer);
        }
        else
        {
            await Task.Delay(Timeout.Infinite, cts.Token);
        }
    }
}
catch (OperationCanceledException)
{
}

Console.WriteLine("Stopping.");
return 0;

void Report(PairingOffer o)
{
    Console.WriteLine($"{Stamp()} pairing code {o.Code} (role {o.Role}, expires {(o.ExpiresAt == DateTimeOffset.MaxValue ? "never" : o.ExpiresAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture))})");
    if (printQr)
    {
        Console.WriteLine(o.QrPayload);
    }
}

static string Stamp() => DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
