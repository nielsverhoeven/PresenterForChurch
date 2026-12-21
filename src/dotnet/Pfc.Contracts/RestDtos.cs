// SPDX-License-Identifier: MIT
namespace Pfc.Contracts;

/// <summary>
/// REST subset for Bitfocus Companion and scripts. All requests need <c>Authorization: Bearer &lt;token&gt;</c>.
/// <c>GET /api/v1/state</c> returns <see cref="StateResponse"/>; the POST endpoints return <see cref="CommandResponse"/>
/// (HTTP 200 for ok, 409 for conflict, 4xx with <see cref="ErrorResponse"/> otherwise).
/// </summary>
public sealed record StateResponse(long Seq, ServiceOutline Service, LiveState State);

/// <summary>Optional body of POST next/previous. Every request body may carry an optional <c>requestId</c>; see the remarks.</summary>
/// <remarks>
/// Every request body may carry an optional <c>requestId</c> (at most 64 characters). A command repeated with the same id
/// within 60 seconds is answered from memory and not executed again, like on the WebSocket (the memory is shared per device).
/// </remarks>
public sealed record StepRequest(long? ExpectedSeq = null, string? RequestId = null);

/// <summary>Body of POST <c>/api/v1/item/goto</c>.</summary>
public sealed record GotoItemRequest(string ItemId, string? RequestId = null);

/// <summary>Body of POST blank and logo.</summary>
public sealed record OnOffRequest(bool On, string? RequestId = null);

/// <summary>Body of POST <c>/api/v1/output/clear</c>.</summary>
public sealed record ClearRequest(string Layer, string? RequestId = null);

/// <summary>Result of a REST command.</summary>
public sealed record CommandResponse(string Status, long Seq, string? Error = null);
