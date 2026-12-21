// SPDX-License-Identifier: MIT
namespace Pfc.Contracts;

/// <summary>Protocol constants shared by the server and the remote app.</summary>
public static class ContractConstants
{
    /// <summary>Wire contract version, sent in <c>hello</c> and <c>welcome</c>. Bump on every breaking change.</summary>
    public const int ApiVersion = 1;

    /// <summary>mDNS / DNS-SD service type the server advertises.</summary>
    public const string MdnsServiceType = "_pfc._tcp";

    /// <summary>WebSocket sub-protocol requested by clients.</summary>
    public const string WebSocketSubProtocol = "pfc.v1";

    /// <summary>Number of digits in a pairing code.</summary>
    public const int PairingCodeLength = 6;
}

/// <summary>HTTP and WebSocket paths.</summary>
public static class ApiPaths
{
    public const string Base = "/api/v1";
    public const string PairStart = Base + "/pair/start";
    public const string PairComplete = Base + "/pair/complete";
    public const string WebSocket = Base + "/ws";

    // REST subset for Bitfocus Companion (Bearer token).
    public const string State = Base + "/state";
    public const string Next = Base + "/slide/next";
    public const string Previous = Base + "/slide/previous";
    public const string GotoItem = Base + "/item/goto";
    public const string Blank = Base + "/output/blank";
    public const string Logo = Base + "/output/logo";
    public const string Clear = Base + "/output/clear";
}

/// <summary>Roles a paired device can have.</summary>
public static class Roles
{
    public const string Remote = "remote";
    public const string Operator = "operator";
    public const string StageViewer = "stage-viewer";

    public static bool IsValid(string? role) => role is Remote or Operator or StageViewer;
}

/// <summary>Error codes used in <c>result</c> messages and REST error bodies.</summary>
public static class ErrorCodes
{
    public const string Unauthorized = "unauthorized";
    public const string Forbidden = "forbidden";
    public const string Conflict = "conflict";
    public const string Invalid = "invalid";
    public const string RateLimited = "rate_limited";
    public const string UnsupportedVersion = "unsupported_version";
    public const string NotFound = "not_found";

    /// <summary>Nobody at the PfC computer answered the pairing prompt in time (HTTP 408 on <c>pair/complete</c>).</summary>
    public const string ApprovalTimeout = "approval_timeout";
}

/// <summary>Message <c>type</c> discriminators of the WebSocket envelope.</summary>
public static class MessageTypes
{
    // Client -> server
    public const string Hello = "hello";
    public const string Command = "command";

    // Server -> client
    public const string Welcome = "welcome";
    public const string Snapshot = "snapshot";
    public const string Event = "event";
    public const string ServiceChanged = "service.changed";
    public const string Result = "result";
    public const string Pong = "pong";
    public const string Clients = "clients";
    public const string Bye = "bye";
}

/// <summary>Command names carried in <see cref="CommandMessage.Name"/>.</summary>
public static class CommandNames
{
    public const string SlideNext = "slide.next";
    public const string SlidePrev = "slide.prev";
    public const string SlideGoto = "slide.goto";
    public const string ItemGoto = "item.goto";
    public const string OutputBlank = "output.blank";
    public const string OutputLogo = "output.logo";
    public const string OutputClear = "output.clear";
    public const string SnapshotRequest = "snapshot.request";
    public const string Ping = "ping";
}

/// <summary>Values of <see cref="ResultMessage.Status"/>.</summary>
public static class ResultStatus
{
    public const string Ok = "ok";
    public const string Conflict = "conflict";
    public const string Error = "error";
}

/// <summary>Values of <see cref="ByeMessage.Reason"/>.</summary>
public static class ByeReasons
{
    public const string Revoked = "revoked";
    public const string Version = "version";
}

/// <summary>Output layers that <c>output.clear</c> accepts.</summary>
public static class Layers
{
    public const string Slide = "slide";
    public const string Message = "message";
    public const string LowerThird = "lowerThird";
    public const string Overlay = "overlay";
    public const string All = "all";
}

/// <summary>Kinds of service items.</summary>
public static class ItemKinds
{
    public const string Song = "song";
    public const string Reading = "reading";
    public const string Text = "text";
    public const string Media = "media";
    public const string Presentation = "presentation";
}
