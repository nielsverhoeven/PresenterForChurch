// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;
using Pfc.Contracts;

namespace Pfc.Server;

/// <summary>An open pairing window, as shown to the operator.</summary>
/// <param name="Code">The six-digit code to type on the phone.</param>
/// <param name="ExpiresAt">When the code stops working (<see cref="DateTimeOffset.MaxValue"/> for the simulator's fixed code).</param>
/// <param name="Role">The role the pairing device will get.</param>
/// <param name="QrPayload">The <c>pfc://pair?...</c> URI for the QR code.</param>
public sealed record PairingOffer(string Code, DateTimeOffset ExpiresAt, string Role, string QrPayload);

/// <summary>Outcome class of a pairing step.</summary>
internal enum PairingStatus { Ok, Invalid, Unauthorized, Forbidden, NotOpen, RateLimited }

internal readonly record struct PairStartOutcome(PairingStatus Status, PairStartResponse? Response = null, int RetryAfterSeconds = 0, string? Message = null);

/// <summary>
/// The pairing state machine: one open offer (code), pending attempts, proofs, rate limiting. Pure logic with an
/// injected clock; the HTTP layer only translates.
/// </summary>
/// <remarks>
/// Threat model and why the limits look like this:
/// <list type="bullet">
/// <item>The code has only 10^6 values. <c>complete</c> allows 5 wrong attempts per minute, then blocks pairing for
/// a minute (<c>rate_limited</c>); an offer is also cancelled after <see cref="MaxWrongPerOffer"/> wrong attempts in total.</item>
/// <item><c>start</c> hands out an HMAC proof keyed with the code. A proof is a verifier for the code: whoever holds one
/// can test all 10^6 codes offline in milliseconds, no rate limit applies to that. So the number of proofs per offer is
/// capped at <see cref="MaxProofsPerOffer"/> (the offer is invalidated by the call after that), <c>start</c> is blocked
/// while pairing is blocked, and a stored pending attempt is bound to the offer it was started for.</item>
/// <item>This cannot stop an attacker on the LAN who calls <c>start</c> inside the open window (2 minutes) before the
/// operator's phone does: the 6 digits then add no secrecy. The mitigations are the short window, single use, and the
/// optional operator approval (<see cref="RemoteServerOptions.PairingApprover"/>), which the UI should always set.
/// The QR path is not affected: it carries the code only to the scanning phone.</item>
/// </list>
/// </remarks>
internal sealed class PairingManager
{
    public const int MaxProofsPerOffer = 3;
    public const int MaxWrongPerOffer = 10;
    public const int MaxWrongPerWindow = 5;
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan BlockDuration = TimeSpan.FromMinutes(1);
    private const int MaxPending = 16;

    private readonly object _gate = new();
    private readonly TimeProvider _time;
    private readonly string? _fixedCode;
    private readonly Queue<DateTimeOffset> _failures = new();
    private readonly Dictionary<string, Pending> _pending = new(StringComparer.Ordinal);
    private Offer? _offer;
    private DateTimeOffset _blockedUntil = DateTimeOffset.MinValue;
    private long _offerCounter;

    public PairingManager(TimeProvider time, string? fixedCode)
    {
        _time = time;
        _fixedCode = fixedCode;
        if (fixedCode is not null && !PairingProof.IsValidCode(fixedCode))
        {
            throw new ArgumentException("The fixed pairing code must be six digits.", nameof(fixedCode));
        }
    }

    private sealed class Offer
    {
        public required long Id { get; init; }
        public required string Code { get; init; }
        public required string Role { get; init; }
        public required DateTimeOffset ExpiresAt { get; init; }
        public required bool Fixed { get; init; }
        public int Proofs { get; set; }
        public int Wrong { get; set; }
    }

    private sealed record Pending(string DeviceName, string Platform, byte[] Nonce, long OfferId, DateTimeOffset CreatedAt);

    /// <summary>Opens a pairing window, replacing any open one.</summary>
    public (string Code, DateTimeOffset ExpiresAt, string Role) Begin(string role)
    {
        if (!Roles.IsValid(role))
        {
            throw new ArgumentException("Unknown role.", nameof(role));
        }

        lock (_gate)
        {
            DateTimeOffset now = _time.GetUtcNow();
            bool isFixed = _fixedCode is not null;
            var offer = new Offer
            {
                Id = ++_offerCounter,
                Code = _fixedCode ?? PairingProof.NewCode(),
                Role = role,
                ExpiresAt = isFixed ? DateTimeOffset.MaxValue : now + CodeLifetime,
                Fixed = isFixed,
            };
            _offer = offer;
            _pending.Clear();
            return (offer.Code, offer.ExpiresAt, offer.Role);
        }
    }

    public void Cancel()
    {
        lock (_gate)
        {
            _offer = null;
            _pending.Clear();
        }
    }

    public bool IsOpen
    {
        get
        {
            lock (_gate)
            {
                return ActiveOffer(_time.GetUtcNow()) is not null;
            }
        }
    }

    /// <summary><c>pair/start</c>: validates the request and, when pairing is open, returns the proof.</summary>
    public PairStartOutcome Start(PairStartRequest request, string serverName, byte[] spkiHash)
    {
        if (string.IsNullOrWhiteSpace(request.DeviceName) || request.DeviceName.Length > 64
            || !PairingProof.TryDecode(request.ClientNonce, out byte[] nonce) || nonce.Length is < PairingProof.MinNonceLength or > 64)
        {
            return new PairStartOutcome(PairingStatus.Invalid, Message: "Invalid pairing request.");
        }

        string platform = request.Platform is Platforms.Android or Platforms.Ios ? request.Platform : Platforms.Other;
        lock (_gate)
        {
            DateTimeOffset now = _time.GetUtcNow();
            if (BlockedFor(now) is { } retry)
            {
                return new PairStartOutcome(PairingStatus.RateLimited, RetryAfterSeconds: retry);
            }

            Offer? offer = ActiveOffer(now);
            if (offer is null)
            {
                return new PairStartOutcome(PairingStatus.NotOpen, Message: "Pairing is not open.");
            }

            if (!offer.Fixed)
            {
                offer.Proofs++;
                if (offer.Proofs > MaxProofsPerOffer)
                {
                    // Enough proofs were handed out for this code; more would only help offline guessing.
                    _offer = null;
                    _pending.Clear();
                    return new PairStartOutcome(PairingStatus.NotOpen, Message: "Pairing is not open.");
                }
            }

            string id = PairingProof.ToBase64Url(RandomNumberGenerator.GetBytes(16));
            if (_pending.Count >= MaxPending)
            {
                string oldest = _pending.OrderBy(p => p.Value.CreatedAt).First().Key;
                _pending.Remove(oldest);
            }

            _pending[id] = new Pending(request.DeviceName.Trim(), platform, nonce, offer.Id, now);
            byte[] proof = PairingProof.Compute(offer.Code, nonce, spkiHash);
            return new PairStartOutcome(PairingStatus.Ok, new PairStartResponse(id, serverName, Convert.ToBase64String(spkiHash), Convert.ToBase64String(proof)));
        }
    }

    /// <summary>Result of verifying a code; on success the offer is consumed (unless fixed).</summary>
    internal readonly record struct Verified(PairingStatus Status, PairingRequest? Request, string? Role, int RetryAfterSeconds);

    /// <summary><c>pair/complete</c> step 1: checks the code. Counts wrong attempts and applies the block.</summary>
    public Verified Verify(PairCompleteRequest request)
    {
        lock (_gate)
        {
            DateTimeOffset now = _time.GetUtcNow();
            if (BlockedFor(now) is { } retry)
            {
                return new Verified(PairingStatus.RateLimited, null, null, retry);
            }

            Offer? offer = ActiveOffer(now);
            if (offer is null)
            {
                // Expired, used or never opened. Not counted: nothing can be guessed here.
                return new Verified(PairingStatus.Unauthorized, null, null, 0);
            }

            Pending? pending = null;
            if (request.PairingId is not null)
            {
                _pending.TryGetValue(request.PairingId, out pending);
            }

            bool codeOk = request.Code is not null && PairingProof.IsValidCode(request.Code)
                && CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(request.Code), System.Text.Encoding.ASCII.GetBytes(offer.Code));
            if (pending is null || pending.OfferId != offer.Id || !codeOk)
            {
                return RecordFailure(offer, now);
            }

            _pending.Remove(request.PairingId!);
            if (!offer.Fixed)
            {
                _offer = null;
                _pending.Clear();
            }

            return new Verified(PairingStatus.Ok, new PairingRequest(pending.DeviceName, pending.Platform, offer.Role), offer.Role, 0);
        }
    }

    private Verified RecordFailure(Offer offer, DateTimeOffset now)
    {
        _failures.Enqueue(now);
        while (_failures.Count > 0 && now - _failures.Peek() >= RateWindow)
        {
            _failures.Dequeue();
        }

        offer.Wrong++;
        if (_failures.Count >= MaxWrongPerWindow)
        {
            _blockedUntil = now + BlockDuration;
            _failures.Clear();
        }

        if (!offer.Fixed && offer.Wrong >= MaxWrongPerOffer)
        {
            _offer = null;
            _pending.Clear();
        }

        return new Verified(PairingStatus.Unauthorized, null, null, 0);
    }

    private int? BlockedFor(DateTimeOffset now)
    {
        if (now >= _blockedUntil)
        {
            return null;
        }

        return Math.Max(1, (int)Math.Ceiling((_blockedUntil - now).TotalSeconds));
    }

    private Offer? ActiveOffer(DateTimeOffset now)
    {
        if (_offer is { } o && now >= o.ExpiresAt)
        {
            _offer = null;
            _pending.Clear();
        }

        return _offer;
    }
}
