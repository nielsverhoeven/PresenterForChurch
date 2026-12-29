// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace Pfc.Desktop.Ai;

/// <summary>
/// The local connection between <c>pfc-desktop mcp</c> (started by an AI tool) and the running application: a named pipe that only
/// the signed-in user of this computer can open. There is no network port and no password.
/// </summary>
public static class AiPipe
{
    /// <summary>Environment variable that overrides the name (a second installation, tests).</summary>
    public const string EnvironmentVariable = "PFC_AI_PIPE";

    /// <summary>The name for this user.</summary>
    public static string Name
    {
        get
        {
            if (Environment.GetEnvironmentVariable(EnvironmentVariable) is { Length: > 0 } given)
            {
                return given;
            }

            byte[] user = SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserDomainName + "\\" + Environment.UserName));
            string name = "pfc-ai-" + Convert.ToHexStringLower(user.AsSpan(0, 8));
            // Elsewhere .NET puts the pipe in the temp folder, which can differ between the two programs; an absolute path cannot.
            return OperatingSystem.IsWindows() ? name : "/tmp/" + name;
        }
    }

    /// <summary>
    /// A new server end. <paramref name="first"/> fails with an <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/>
    /// when another program has the name already.
    /// </summary>
    public static NamedPipeServerStream Listen(string name, bool first) => new(
        name,
        PipeDirection.InOut,
        NamedPipeServerStream.MaxAllowedServerInstances,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None));

    /// <summary>Connects to the application; throws <see cref="TimeoutException"/> or <see cref="IOException"/> when it does not listen.</summary>
    public static async Task<NamedPipeClientStream> ConnectAsync(string name, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(timeout, cancellationToken).ConfigureAwait(false);
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
