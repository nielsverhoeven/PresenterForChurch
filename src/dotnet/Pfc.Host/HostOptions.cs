// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Net;

namespace Pfc.Host;

/// <summary>Command line of <c>pfc-host</c>.</summary>
internal sealed record HostOptions
{
    public const string Usage = """
        pfc-host - Presenter for Church without a window (library, engine, NDI, remote server)

          --library <path>     library database (default: the per-user library; with --demo: a temporary one)
          --bind <ip>          address of the remote server (default: stored setting, else the first LAN interface)
          --port <n>           port of the remote server (default 47800)
          --demo               load a built-in demo service (invented placeholder content) into the library and show it
          --pair-code <code>   TESTING ONLY: fixed six-digit pairing code that never expires; approves every device (needs --bind)
          --approve-all        approve every pairing request without asking (testing; needs --bind)
          --screen             also open the audience screen (default: off; the host runs headless)
          --windowed           open the audience screen as a normal window (with --screen; debugging)
          --no-engine          do not start the engine, the NDI gateways and the previews
          --no-remote          do not start the remote server
          --gateway-dry-run    gateways read the rings but do not load NDI (machines without NDI)
          --no-mdns            do not advertise the server on the network
          -h, --help           this text

        Environment: PFC_ENGINE_BIN, PFC_GATEWAY_BIN name the engine and gateway programs when they are not next to pfc-host.
        """;

    public string? Library { get; init; }

    public IPAddress? Bind { get; init; }

    public int? Port { get; init; }

    public bool Demo { get; init; }

    public string? PairCode { get; init; }

    public bool ApproveAll { get; init; }

    public bool Screen { get; init; }

    public bool Windowed { get; init; }

    public bool NoEngine { get; init; }

    public bool NoRemote { get; init; }

    public bool DryRun { get; init; }

    public bool NoMdns { get; init; }

    public bool Help { get; init; }

    /// <summary>Parses the arguments; throws <see cref="ArgumentException"/> with a message for the user.</summary>
    public static HostOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var o = new HostOptions();
        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i];
            string Next() => i + 1 < args.Count ? args[++i] : throw new ArgumentException($"Missing value for {a}.");
            switch (a)
            {
                case "--library": o = o with { Library = Next() }; break;
                case "--bind":
                    string b = Next();
                    o = o with { Bind = IPAddress.TryParse(b, out IPAddress? ip) ? ip : throw new ArgumentException("--bind must be an IP address.") };
                    break;
                case "--port":
                    o = o with { Port = int.TryParse(Next(), NumberStyles.None, CultureInfo.InvariantCulture, out int p) && p is >= 0 and < 65536 ? p : throw new ArgumentException("--port must be a number from 0 to 65535.") };
                    break;
                case "--demo": o = o with { Demo = true }; break;
                case "--pair-code":
                    string code = Next();
                    o = o with { PairCode = code.Length == 6 && code.All(char.IsAsciiDigit) ? code : throw new ArgumentException("--pair-code must be exactly six digits.") };
                    break;
                case "--approve-all": o = o with { ApproveAll = true }; break;
                case "--screen": o = o with { Screen = true }; break;
                case "--windowed": o = o with { Windowed = true }; break;
                case "--no-engine": o = o with { NoEngine = true }; break;
                case "--no-remote": o = o with { NoRemote = true }; break;
                case "--gateway-dry-run": o = o with { DryRun = true }; break;
                case "--no-mdns": o = o with { NoMdns = true }; break;
                case "-h" or "--help": o = o with { Help = true }; break;
                default: throw new ArgumentException($"Unknown option {a}.");
            }
        }

        if ((o.ApproveAll || o.PairCode is not null) && o.Bind is null && !o.NoRemote)
        {
            throw new ArgumentException("--approve-all and --pair-code switch pairing protection off; they need an explicit --bind <ip> (for example --bind 127.0.0.1) so that they are never exposed to the LAN by accident.");
        }

        return o;
    }
}
