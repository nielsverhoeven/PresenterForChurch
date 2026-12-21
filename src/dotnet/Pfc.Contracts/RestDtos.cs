// SPDX-License-Identifier: MIT
namespace Pfc.Contracts;

/// <summary>
/// REST subset for Bitfocus Companion and scripts. All requests need <c>Authorization: Bearer &lt;token&gt;</c>.
/// <c>GET /api/v1/state</c> returns <see cref="StateResponse"/>; the POST endpoints return <see cref="CommandResponse"/>
/// (HTTP 200 for ok, 409 for conflict, 4xx with <see cref="ErrorResponse"/> otherwise).
/// </summary>
public sealed record StateResponse(long Seq, ServiceOutline Service, LiveState State);

/// <summary>Optional body of POST next/previous.</summary>
public sealed record StepRequest(long? ExpectedSeq = null);

/// <summary>Body of POST <c>/api/v1/item/goto</c>.</summary>
public sealed record GotoItemRequest(string ItemId);

/// <summary>Body of POST blank and logo.</summary>
public sealed record OnOffRequest(bool On);

/// <summary>Body of POST <c>/api/v1/output/clear</c>.</summary>
public sealed record ClearRequest(string Layer);

/// <summary>Result of a REST command.</summary>
public sealed record CommandResponse(string Status, long Seq, string? Error = null);
