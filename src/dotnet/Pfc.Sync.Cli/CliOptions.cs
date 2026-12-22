// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Sync.Cli;

internal enum CliCommand
{
    Help,
    Version,
    Status,
    Connect,
    Sync,
    Disconnect,
}

/// <summary>The parsed command line. Error messages never repeat a value: it could be the enrolment code.</summary>
internal sealed record CliOptions
{
    public const string LibraryVariable = "PFC_LIBRARY";

    public const string CodeVariable = "PFC_SYNC_CODE";

    public CliCommand Command { get; init; }

    public string Library { get; init; } = string.Empty;

    public string? Server { get; init; }

    /// <summary>From <c>--code</c> or the environment; null when it still has to be asked.</summary>
    public string? Code { get; init; }

    public string? DeviceName { get; init; }

    public bool Create { get; init; }

    /// <summary>The new "send my changes" setting; null keeps the stored one.</summary>
    public bool? Push { get; init; }

    public bool Json { get; init; }

    /// <summary>Parses the arguments. Returns null and sets <paramref name="error"/> when they are wrong.</summary>
    public static CliOptions? Parse(IReadOnlyList<string> args, Func<string, string?> environment, out string error)
    {
        error = string.Empty;
        if (args.Any(a => a is "--help" or "-h" or "-?"))
        {
            return new CliOptions { Command = CliCommand.Help };
        }

        if (args.Contains("--version"))
        {
            return new CliOptions { Command = CliCommand.Version };
        }

        if (args.Count == 0)
        {
            error = "No command given.";
            return null;
        }

        CliCommand? command = args[0] switch
        {
            "status" => CliCommand.Status,
            "connect" => CliCommand.Connect,
            "sync" => CliCommand.Sync,
            "disconnect" => CliCommand.Disconnect,
            _ => null,
        };
        if (command is null)
        {
            error = "Unknown command.";
            return null;
        }

        var o = new CliOptions { Command = command.Value };
        string? library = null;
        for (int i = 1; i < args.Count; i++)
        {
            string a = args[i];
            bool connect = o.Command == CliCommand.Connect;
            bool sync = o.Command == CliCommand.Sync;
            switch (a)
            {
                case "--library":
                case "--server" when connect:
                case "--code" when connect:
                case "--name" when connect:
                    if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        error = $"Missing value for {a}.";
                        return null;
                    }

                    string value = args[++i];
                    if (a == "--library") { library = value; }
                    else if (a == "--server") { o = o with { Server = value }; }
                    else if (a == "--code") { o = o with { Code = value }; }
                    else { o = o with { DeviceName = value }; }

                    break;
                case "--create" when connect:
                    o = o with { Create = true };
                    break;
                case "--push" or "--no-push" when sync:
                    bool push = a == "--push";
                    if (o.Push is { } before && before != push)
                    {
                        error = "--push and --no-push cannot be used together.";
                        return null;
                    }

                    o = o with { Push = push };
                    break;
                case "--json" when sync:
                    o = o with { Json = true };
                    break;
                default:
                    error = a.StartsWith('-')
                        ? $"Unknown option for {args[0]}: {a.Split('=')[0]}"
                        : $"Unexpected argument for {args[0]}.";
                    return null;
            }
        }

        library ??= NotBlank(environment(LibraryVariable));
        if (library is null)
        {
            error = $"--library is required (or set the environment variable {LibraryVariable}).";
            return null;
        }

        if (o.Command == CliCommand.Connect)
        {
            if (o.Server is null)
            {
                error = "--server is required.";
                return null;
            }

            o = o with { Code = o.Code ?? NotBlank(environment(CodeVariable)) };
        }

        return o with { Library = library };
    }

    private static string? NotBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}
