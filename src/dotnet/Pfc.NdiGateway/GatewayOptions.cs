// SPDX-License-Identifier: GPL-3.0-only WITH LicenseRef-PfC-NDI-exception
namespace Pfc.NdiGateway;

/// <summary>Command line of the gateway (spike S1). The launcher (B04) will pass JSON instead.</summary>
internal sealed record GatewayOptions
{
    public required string Ring { get; init; }
    public string Name { get; init; } = "PFC Stream";
    public string? Groups { get; init; }
    public List<string> Adapters { get; init; } = [];
    public string? Discovery { get; init; }
    public string? ConfigDir { get; init; }
    public int StatsSeconds { get; init; } = 5;
    public int Seconds { get; init; }
    public bool DryRun { get; init; }
    public bool ExitOnStdinEof { get; init; }

    public const string Usage = """
        Usage: Pfc.NdiGateway --ring <path> [options]

          --ring <path>         Ring file written by pfc-engine (same path).
          --name <name>         NDI source name (default "PFC Stream"); receivers see "<PC> (<name>)".
          --groups <list>       NDI groups to send in (comma-separated; default: public).
          --adapter <ip>        Bind to the network card with this IPv4 address; repeatable.
          --discovery <hosts>   Discovery server(s), comma-separated, optional ":port".
          --config-dir <dir>    Folder for this gateway's ndi-config.v1.json (default: next to the ring).
          --stats <seconds>     Seconds between statistics lines (default 5).
          --seconds <n>         Stop after n seconds (default: run until Ctrl+C).
          --dry-run             Do not load NDI; read the ring and discard the frames.
          --exit-on-stdin-eof   Stop when standard input reaches end-of-file (the launcher died).

        The launcher reads standard output: lines "PFC-STATUS <state> [message]" with state one of
        starting, runtime-missing, running, stopped. Exit codes: 0 done, 2 bad command line,
        3 NDI runtime missing, 4 ring is not an NDI ring.
        """;

    public static GatewayOptions Parse(IReadOnlyList<string> args)
    {
        string? ring = null, name = null, groups = null, discovery = null, configDir = null;
        var adapters = new List<string>();
        int stats = 5, seconds = 0;
        bool dry = false, exitOnEof = false;
        for (int i = 0; i < args.Count; i++)
        {
            string Next() => i + 1 < args.Count ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            switch (args[i])
            {
                case "--ring": ring = Next(); break;
                case "--name": name = Next(); break;
                case "--groups": groups = Next(); break;
                case "--adapter":
                    var ip = Next();
                    if (!System.Net.IPAddress.TryParse(ip, out _))
                        throw new ArgumentException($"--adapter expects an IP address, got '{ip}'.");
                    adapters.Add(ip);
                    break;
                case "--discovery": discovery = Next(); break;
                case "--config-dir": configDir = Next(); break;
                case "--stats": stats = int.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture); break;
                case "--seconds": seconds = int.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture); break;
                case "--dry-run": dry = true; break;
                case "--exit-on-stdin-eof": exitOnEof = true; break;
                default: throw new ArgumentException($"Unknown option '{args[i]}'.");
            }
        }
        if (ring is null)
            throw new ArgumentException("--ring is required.");
        if (string.IsNullOrWhiteSpace(name ?? "x"))
            throw new ArgumentException("--name must not be empty.");
        return new GatewayOptions
        {
            Ring = ring,
            Name = name ?? "PFC Stream",
            Groups = groups,
            Adapters = adapters,
            Discovery = discovery,
            ConfigDir = configDir,
            StatsSeconds = Math.Max(1, stats),
            Seconds = Math.Max(0, seconds),
            DryRun = dry,
            ExitOnStdinEof = exitOnEof,
        };
    }
}
