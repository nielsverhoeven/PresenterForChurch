// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;

namespace Pfc.Engine.Client;

/// <summary>How to start a program that was found: a native executable, or a managed dll run through <c>dotnet</c>.</summary>
/// <param name="FileName">The executable (or <c>dotnet</c>).</param>
/// <param name="PrefixArguments">Arguments that come before the program's own (the dll path).</param>
public sealed record LaunchTarget(string FileName, IReadOnlyList<string> PrefixArguments)
{
    /// <summary>Creates a process start info with redirected pipes.</summary>
    public ProcessStartInfo CreateStartInfo(IEnumerable<string> arguments, bool redirectStdin = true, bool redirectStdout = true)
    {
        var psi = new ProcessStartInfo(FileName)
        {
            RedirectStandardInput = redirectStdin,
            RedirectStandardOutput = redirectStdout,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string a in PrefixArguments)
        {
            psi.ArgumentList.Add(a);
        }

        foreach (string a in arguments)
        {
            psi.ArgumentList.Add(a);
        }

        return psi;
    }
}

/// <summary>Finds <c>pfc-engine</c> and <c>Pfc.NdiGateway</c>: explicit path, environment variable, next to the app, or the repository's build output.</summary>
public static class BinaryLocator
{
    /// <summary>Environment variable that names the engine binary.</summary>
    public const string EngineEnvironmentVariable = "PFC_ENGINE_BIN";

    /// <summary>Environment variable that names the gateway binary (exe, or the dll).</summary>
    public const string GatewayEnvironmentVariable = "PFC_GATEWAY_BIN";

    /// <summary>Finds the engine; null when it cannot be found.</summary>
    public static LaunchTarget? FindEngine(string? explicitPath = null)
    {
        string exe = OperatingSystem.IsWindows() ? "pfc-engine.exe" : "pfc-engine";
        return Find(explicitPath, EngineEnvironmentVariable, [exe], RepoCandidates("src", "native", "target", "release", exe)
            .Concat(RepoCandidates("src", "native", "target", "debug", exe)));
    }

    /// <summary>Finds the gateway; null when it cannot be found.</summary>
    public static LaunchTarget? FindGateway(string? explicitPath = null)
    {
        string exe = OperatingSystem.IsWindows() ? "Pfc.NdiGateway.exe" : "Pfc.NdiGateway";
        var repo = new List<string>();
        foreach (string config in new[] { "Release", "Debug" })
        {
            string dir = Path.Combine("src", "dotnet", "Pfc.NdiGateway", "bin", config, "net10.0");
            repo.AddRange(RepoCandidates(dir, exe));
            repo.AddRange(RepoCandidates(dir, "Pfc.NdiGateway.dll"));
        }

        return Find(explicitPath, GatewayEnvironmentVariable, [exe, "Pfc.NdiGateway.dll"], repo);
    }

    private static LaunchTarget? Find(string? explicitPath, string envVar, string[] nextToApp, IEnumerable<string> repoCandidates)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return File.Exists(explicitPath) ? ToTarget(explicitPath) : null;
        }

        string? env = Environment.GetEnvironmentVariable(envVar);
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
        {
            return ToTarget(env);
        }

        foreach (string name in nextToApp)
        {
            string path = Path.Combine(AppContext.BaseDirectory, name);
            if (File.Exists(path))
            {
                return ToTarget(path);
            }
        }

        foreach (string path in repoCandidates)
        {
            if (File.Exists(path))
            {
                return ToTarget(path);
            }
        }

        return null;
    }

    private static LaunchTarget ToTarget(string path)
    {
        path = Path.GetFullPath(path);
        if (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            string host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } h && File.Exists(h) ? h : "dotnet";
            return new LaunchTarget(host, [path]);
        }

        return new LaunchTarget(path, []);
    }

    /// <summary>Walks up from the app folder and the current folder to a repository root (a folder with <c>src/native</c> and <c>src/dotnet</c>).</summary>
    private static IEnumerable<string> RepoCandidates(params string[] relative)
    {
        string tail = Path.Combine(relative);
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (DirectoryInfo? d = new(start); d is not null; d = d.Parent)
            {
                if (Directory.Exists(Path.Combine(d.FullName, "src", "native")) && Directory.Exists(Path.Combine(d.FullName, "src", "dotnet")))
                {
                    yield return Path.Combine(d.FullName, tail);
                    break;
                }
            }
        }
    }
}
