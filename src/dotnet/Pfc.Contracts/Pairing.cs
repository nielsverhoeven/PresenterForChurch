// SPDX-License-Identifier: MIT
namespace Pfc.Contracts;

/// <summary>Platform names for <see cref="PairStartRequest.Platform"/>.</summary>
public static class Platforms
{
    public const string Android = "android";
    public const string Ios = "ios";
    public const string Other = "other";
}

/// <summary>
/// <c>POST /api/v1/pair/start</c>. Sent before the user's code is revealed to the server. The server answers with a
/// proof that only a holder of the code and of the certificate key can produce.
/// </summary>
/// <param name="DeviceName">Name shown to the operator.</param>
/// <param name="Platform">One of <see cref="Platforms"/>.</param>
/// <param name="ClientNonce">Base64 of at least 16 random bytes.</param>
/// <param name="SasCommitment">Base64 SHA-256 of a random 16-byte SAS nonce that is revealed only in <c>complete</c>
/// (<see cref="PairingProof.ComputeSasCommitment"/>). Required: the server refuses pairing without it.</param>
public sealed record PairStartRequest(string DeviceName, string Platform, string ClientNonce, string? SasCommitment = null);

/// <summary>
/// Response to <see cref="PairStartRequest"/>.
/// </summary>
/// <param name="PairingId">Opaque id of this pairing attempt; echoed in <c>complete</c>.</param>
/// <param name="ServerName">Display name of the server.</param>
/// <param name="SpkiHash">Base64 SHA-256 of the server certificate's SubjectPublicKeyInfo.</param>
/// <param name="Proof">Base64 of <see cref="PairingProof.Compute"/> over (client nonce, SPKI hash), keyed with the code.</param>
/// <param name="ServerNonce">Base64 of 16 random bytes chosen by the server; part of the short authentication string.</param>
public sealed record PairStartResponse(string PairingId, string ServerName, string SpkiHash, string Proof, string? ServerNonce = null);

/// <summary><c>POST /api/v1/pair/complete</c>. Sent only after the client verified the proof and pinned the hash.</summary>
/// <param name="PairingId">The id from <see cref="PairStartResponse"/>.</param>
/// <param name="Code">The six-digit code.</param>
/// <param name="SasNonce">The nonce committed to in <see cref="PairStartRequest.SasCommitment"/>. Required.</param>
public sealed record PairCompleteRequest(string PairingId, string Code, string? SasNonce = null);

/// <summary>Pairing result. The token is returned once and never again.</summary>
/// <param name="Token">Bearer token for REST and WebSocket.</param>
/// <param name="DeviceId">Id of this device, as in <c>welcome</c>.</param>
/// <param name="Role">One of <see cref="Roles"/>.</param>
public sealed record PairCompleteResponse(string Token, string DeviceId, string Role);

/// <summary>Body of an error response (REST and pairing).</summary>
/// <param name="Error">An <see cref="ErrorCodes"/> value.</param>
/// <param name="Message">Human-readable detail; not for matching.</param>
/// <param name="RetryAfterSeconds">Set with <see cref="ErrorCodes.RateLimited"/>.</param>
public sealed record ErrorResponse(string Error, string? Message = null, int? RetryAfterSeconds = null);
