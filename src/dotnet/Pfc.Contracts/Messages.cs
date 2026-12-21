// SPDX-License-Identifier: MIT
using System.Text.Json.Serialization;

namespace Pfc.Contracts;

/// <summary>Arguments of a command. Which members apply depends on the command name.</summary>
/// <param name="ItemId"><c>slide.goto</c>, <c>item.goto</c>.</param>
/// <param name="SlideIndex"><c>slide.goto</c>.</param>
/// <param name="On"><c>output.blank</c>, <c>output.logo</c>.</param>
/// <param name="Layer"><c>output.clear</c>, one of <see cref="Layers"/>.</param>
/// <param name="ClientTime"><c>ping</c>: client clock in Unix milliseconds, echoed in <c>pong</c>.</param>
public sealed record CommandArgs(
    string? ItemId = null,
    int? SlideIndex = null,
    bool? On = null,
    string? Layer = null,
    long? ClientTime = null);

/// <summary>Base of every message the client sends. Discriminated by <c>type</c>.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type", UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(HelloMessage), MessageTypes.Hello)]
[JsonDerivedType(typeof(CommandMessage), MessageTypes.Command)]
public abstract record ClientMessage;

/// <summary>Base of every message the server sends. Discriminated by <c>type</c>.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type", UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(WelcomeMessage), MessageTypes.Welcome)]
[JsonDerivedType(typeof(SnapshotMessage), MessageTypes.Snapshot)]
[JsonDerivedType(typeof(EventMessage), MessageTypes.Event)]
[JsonDerivedType(typeof(ServiceChangedMessage), MessageTypes.ServiceChanged)]
[JsonDerivedType(typeof(ResultMessage), MessageTypes.Result)]
[JsonDerivedType(typeof(PongMessage), MessageTypes.Pong)]
[JsonDerivedType(typeof(ClientsMessage), MessageTypes.Clients)]
[JsonDerivedType(typeof(ByeMessage), MessageTypes.Bye)]
public abstract record ServerMessage;

/// <summary>
/// First message of a connection. The token is taken from <see cref="Token"/> or, when that is null, from the
/// <c>Authorization: Bearer</c> header of the upgrade request. When both are present they must match.
/// </summary>
public sealed record HelloMessage(int ApiVersion, string DeviceName, string? Token = null) : ClientMessage;

/// <summary>A command. <see cref="RequestId"/> makes it idempotent; <see cref="ExpectedSeq"/> is a state precondition.</summary>
/// <param name="RequestId">Unique per command; a repeat within the idempotency window counts once.</param>
/// <param name="Name">One of <see cref="CommandNames"/>.</param>
/// <param name="ExpectedSeq">Sequence number the UI was based on; mismatch gives <c>conflict</c>. Used for next/prev.</param>
/// <param name="Args">Command arguments; may be omitted for commands without arguments.</param>
public sealed record CommandMessage(string RequestId, string Name, long? ExpectedSeq = null, CommandArgs? Args = null) : ClientMessage;

/// <summary>Reply to a valid <c>hello</c>.</summary>
public sealed record WelcomeMessage(int ApiVersion, string ServerName, string Role, string DeviceId) : ServerMessage;

/// <summary>Full state: service outline plus live state. Sent on connect and on <c>snapshot.request</c>.</summary>
public sealed record SnapshotMessage(long Seq, ServiceOutline Service, LiveState State) : ServerMessage;

/// <summary>Live state changed. Carries the full live state, never the service outline.</summary>
public sealed record EventMessage(long Seq, LiveState State) : ServerMessage;

/// <summary>The service outline changed (items added, removed, renamed or re-ordered).</summary>
public sealed record ServiceChangedMessage(long Seq, ServiceOutline Service) : ServerMessage;

/// <summary>Outcome of a command. <see cref="Seq"/> is the server sequence number after handling.</summary>
/// <param name="RequestId">Echo of the command's request id.</param>
/// <param name="Status">One of <see cref="ResultStatus"/>.</param>
/// <param name="Error">An <see cref="ErrorCodes"/> value when status is not ok.</param>
/// <param name="Seq">Current server sequence number.</param>
public sealed record ResultMessage(string RequestId, string Status, long Seq, string? Error = null) : ServerMessage;

/// <summary>Reply to <c>ping</c>; both times are Unix milliseconds.</summary>
public sealed record PongMessage(long ClientTime, long ServerTime, string? RequestId = null) : ServerMessage;

/// <summary>Who is connected; sent on connect and whenever the set changes.</summary>
public sealed record ClientsMessage(IReadOnlyList<ConnectedClient> Connected) : ServerMessage;

/// <summary>The server is closing the connection. <see cref="Reason"/> is one of <see cref="ByeReasons"/>.</summary>
public sealed record ByeMessage(string Reason) : ServerMessage;

/// <summary>Factory helpers for the commands, so callers do not build <see cref="CommandArgs"/> by hand.</summary>
public static class Commands
{
    public static CommandMessage Next(string requestId, long? expectedSeq = null) => new(requestId, CommandNames.SlideNext, expectedSeq);
    public static CommandMessage Prev(string requestId, long? expectedSeq = null) => new(requestId, CommandNames.SlidePrev, expectedSeq);
    public static CommandMessage GotoSlide(string requestId, string itemId, int slideIndex) =>
        new(requestId, CommandNames.SlideGoto, null, new CommandArgs(ItemId: itemId, SlideIndex: slideIndex));
    public static CommandMessage GotoItem(string requestId, string itemId) =>
        new(requestId, CommandNames.ItemGoto, null, new CommandArgs(ItemId: itemId));
    public static CommandMessage Blank(string requestId, bool on) =>
        new(requestId, CommandNames.OutputBlank, null, new CommandArgs(On: on));
    public static CommandMessage Logo(string requestId, bool on) =>
        new(requestId, CommandNames.OutputLogo, null, new CommandArgs(On: on));
    public static CommandMessage Clear(string requestId, string layer) =>
        new(requestId, CommandNames.OutputClear, null, new CommandArgs(Layer: layer));
    public static CommandMessage SnapshotRequest(string requestId) => new(requestId, CommandNames.SnapshotRequest);
    public static CommandMessage Ping(string requestId, long clientTime) =>
        new(requestId, CommandNames.Ping, null, new CommandArgs(ClientTime: clientTime));
}
