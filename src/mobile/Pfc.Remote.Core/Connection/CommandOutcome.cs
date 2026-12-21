// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Remote.Core;

/// <summary>How a command ended.</summary>
public enum CommandResultKind
{
    /// <summary>PfC acknowledged and executed it.</summary>
    Ok,

    /// <summary>The state changed since the button was drawn (<c>expectedSeq</c> mismatch); nothing was done. Refresh, do not retry.</summary>
    Conflict,

    /// <summary>PfC refused (see <see cref="CommandOutcome.Error"/>).</summary>
    Rejected,

    /// <summary>This device's role does not allow it.</summary>
    Forbidden,

    /// <summary>Not connected; the command was not sent.</summary>
    NotConnected,

    /// <summary>The connection broke before the answer arrived. The command may or may not have been executed; it is never sent again.</summary>
    ConnectionLost,

    /// <summary>No answer in time. Like <see cref="ConnectionLost"/>, the command is never sent again.</summary>
    TimedOut,
}

/// <summary>Result of one command.</summary>
/// <param name="Kind">How it ended.</param>
/// <param name="Error">Error code of the server (<c>Pfc.Contracts.ErrorCodes</c>), if any.</param>
/// <param name="Seq">Server sequence number in the answer; 0 when there was none.</param>
/// <param name="RoundTrip">Time from sending to the answer; zero when nothing was sent.</param>
public sealed record CommandOutcome(CommandResultKind Kind, string? Error = null, long Seq = 0, TimeSpan RoundTrip = default)
{
    /// <summary>True for <see cref="CommandResultKind.Ok"/>.</summary>
    public bool IsOk => Kind == CommandResultKind.Ok;

    internal static CommandOutcome Of(CommandResultKind kind) => new(kind);
}
