// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Security.Cryptography;
using Pfc.Contracts;

namespace Pfc.Server;

/// <summary>An open pairing window, as shown to the operator.</summary>
/// <param name="Code">The six-digit code to type on the phone.</param>
/// <param name="ExpiresAt">When the code stops working (<see cref="DateTimeOffset.MaxValue"/> for the simulator's fixed code).</param>
/// <param name="Role">The role the pairing device will get.</param>
/// <param name="QrPayload">The <c>pfc://pair?...</c> URI for the QR code.</param>
public sealed record PairingOffer(string Code, DateTimeOffset ExpiresAt, string Role, string QrPayload);

/// <summary>Pairing activity of one source address, for the operator ("pairing attempts from 192.0.2.7").</summary>
/// <param name="Address">Remote IP address.</param>
/// <param name="Requests">How many <c>pair/start</c> requests it made recently.</param>
/// <param name="WrongCodes">How many wrong or invalid <c>pair/complete</c> requests it made recently.</param>
/// <param name="Blocked">True while this address is rate limited.</param>
/// <param name="LastAt">When it last tried.</param>
public sealed record PairingAttemptInfo(string Address, int Requests, int WrongCodes, bool Blocked, DateTimeOffset LastAt);

/// <summary>Outcome class of a pairing step.</summary>
internal enum PairingStatus { Ok, Invalid, Unauthorized, Forbidden, NotOpen, RateLimited }

internal readonly record struct PairStartOutcome(PairingStatus Status, PairStartResponse? Response = null, int RetryAfterSeconds = 0, string? Message = null);

/// <summary>
/// The pairing state machine: one open offer (code), pending attempts, proofs, rate limiting per source address. Pure logic
/// with an injected clock; the HTTP layer only translates.
/// </summary>
/// <remarks>
/// <para>Threat model and why the limits look like this:</para>
/// <list type="bullet">
/// <item>The code has only 10^6 values. <c>start</c> hands out an HMAC proof keyed with the code, which is a verifier: whoever
/// holds one can test all 10^6 codes offline in about two seconds. So the code is <b>not secret from anyone who can call
/// <c>start</c></b> inside the open window, the QR path included. What protects pairing is the human: the operator approves a new
/// device and compares a short authentication string (SAS, <see cref="PairingProof.ComputeSas"/>) that both ends compute from the key
/// the phone actually saw, its own committed nonce and the device name. An attacker in the middle presents another key, so the
/// strings differ; a rogue device that cracked the code and pairs under a spoofed name shows up as an unknown address, as a second
/// request for the code, and with a string the phone does not show. The residual risk is a human who does not compare; a PAKE
/// would remove the offline attack (design open point V-REM-5).</item>
/// <item>Limits are per source address, so one noisy address cannot lock out the real phone: <see cref="MaxStartsPerIpPerOffer"/>
/// starts per address and offer, <see cref="MaxWrongPerWindow"/> wrong <c>complete</c> calls per address per minute (then that address is
/// blocked for a minute), <see cref="MaxWrongPerOfferPerIp"/> per address and offer. Global backstops: <see cref="MaxProofsPerOffer"/>
/// starts per offer (the offer is closed after that), <see cref="MaxWrongPerWindowGlobal"/> wrong calls per minute from anywhere.</item>
/// </list>
/// </remarks>
internal sealed class PairingManager
{
    public const int MaxStartsPerIpPerOffer = 3;
    public const int MaxProofsPerOffer = 12;
    public const int MaxWrongPerOfferPerIp = 10;
    public const int MaxWrongPerOffer = 30;
    public const int MaxWrongPerWindow = 5;
    public const int MaxWrongPerWindowGlobal = 20;
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan BlockDuration = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ActivityRetention = TimeSpan.FromMinutes(10);
    private const int MaxPending = 16;
    private const int MaxTrackedAddresses = 256;

    private readonly object _gate = new();
    private readonly TimeProvider _time;
    private readonly string? _fixedCode;
    private readonly Queue<DateTimeOffset> _failures = new();
    private readonly Dictionary<string, Pending> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IpState> _ips = new(StringComparer.Ordinal);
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

    /// <summary>Raised (outside the lock, any thread) when the attempt overview changed.</summary>
    public event Action? ActivityChanged;

    private sealed class Offer
    {
        public required long Id { get; init; }
        public required string Code { get; init; }
        public required string Role { get; init; }
        public required DateTimeOffset ExpiresAt { get; init; }
        public required bool Fixed { get; init; }
        public int Starts { get; set; }
        public int Wrong { get; set; }
    }

    private sealed class IpState(string address)
    {
        public string Address { get; } = address;
        public long OfferId { get; set; }
        public int StartsThisOffer { get; set; }
        public int WrongThisOffer { get; set; }
        public int Requests { get; set; }
        public int WrongCodes { get; set; }
        public Queue<DateTimeOffset> Failures { get; } = new();
        public DateTimeOffset BlockedUntil { get; set; } = DateTimeOffset.MinValue;
        public DateTimeOffset LastAt { get; set; }
    }

    private sealed record Pending(string DeviceName, string Platform, byte[] ClientNonce, byte[] ServerNonce, string SasCommitment,
        byte[] SpkiHash, string Address, long OfferId, DateTimeOffset CreatedAt);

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

    /// <summary>Recent pairing activity per source address, most recent first.</summary>
    public IReadOnlyList<PairingAttemptInfo> Activity
    {
        get
        {
            lock (_gate)
            {
                DateTimeOffset now = _time.GetUtcNow();
                return [.. _ips.Values
                    .Where(i => now - i.LastAt < ActivityRetention && (i.Requests > 0 || i.WrongCodes > 0))
                    .OrderByDescending(i => i.LastAt)
                    .Select(i => new PairingAttemptInfo(i.Address, i.Requests, i.WrongCodes, now < i.BlockedUntil || now < _blockedUntil, i.LastAt))];
            }
        }
    }

    /// <summary><c>pair/start</c>: validates the request and, when pairing is open, returns the proof.</summary>
    public PairStartOutcome Start(PairStartRequest request, string serverName, byte[] spkiHash, IPAddress? remote)
    {
        if (string.IsNullOrWhiteSpace(request.DeviceName) || request.DeviceName.Length > 64
            || !PairingProof.TryDecode(request.ClientNonce, out byte[] nonce) || nonce.Length is < PairingProof.MinNonceLength or > 64
            || !PairingProof.TryDecode(request.SasCommitment, out byte[] commitment) || commitment.Length != 32)
        {
            return new PairStartOutcome(PairingStatus.Invalid, Message: "Invalid pairing request.");
        }

        string platform = request.Platform is Platforms.Android or Platforms.Ios ? request.Platform : Platforms.Other;
        string name = DeviceNames.Sanitize(request.DeviceName);
        string address = AddressText(remote);
        PairStartOutcome outcome;
        lock (_gate)
        {
            outcome = StartLocked(name, platform, nonce, request.SasCommitment!, spkiHash, serverName, address);
        }

        ActivityChanged?.Invoke();
        return outcome;
    }

    private PairStartOutcome StartLocked(string name, string platform, byte[] nonce, string commitment, byte[] spkiHash, string serverName, string address)
    {
        DateTimeOffset now = _time.GetUtcNow();
        IpState ip = Track(address, now);
        if (BlockedFor(ip, now) is { } retry)
        {
            return new PairStartOutcome(PairingStatus.RateLimited, RetryAfterSeconds: retry);
        }

        Offer? offer = ActiveOffer(now);
        if (offer is null)
        {
            return new PairStartOutcome(PairingStatus.NotOpen, Message: "Pairing is not open.");
        }

        ip.Requests++;
        if (ip.OfferId != offer.Id)
        {
            ip.OfferId = offer.Id;
            ip.StartsThisOffer = 0;
            ip.WrongThisOffer = 0;
        }

        if (!offer.Fixed)
        {
            ip.StartsThisOffer++;
            if (ip.StartsThisOffer > MaxStartsPerIpPerOffer)
            {
                // This address already got its proofs for this code. Other addresses are not affected.
                int left = Math.Max(1, (int)Math.Ceiling((offer.ExpiresAt - now).TotalSeconds));
                return new PairStartOutcome(PairingStatus.RateLimited, RetryAfterSeconds: left);
            }

            offer.Starts++;
            if (offer.Starts > MaxProofsPerOffer)
            {
                // Enough proofs were handed out for this code, to many addresses; more would only help offline guessing.
                _offer = null;
                _pending.Clear();
                return new PairStartOutcome(PairingStatus.NotOpen, Message: "Pairing is not open.");
            }
        }
        else
        {
            offer.Starts++;
        }

        string id = PairingProof.ToBase64Url(RandomNumberGenerator.GetBytes(16));
        if (_pending.Count >= MaxPending)
        {
            string oldest = _pending.OrderBy(p => p.Value.CreatedAt).First().Key;
            _pending.Remove(oldest);
        }

        byte[] serverNonce = RandomNumberGenerator.GetBytes(PairingProof.SasNonceLength);
        _pending[id] = new Pending(name, platform, nonce, serverNonce, commitment, spkiHash, address, offer.Id, now);
        byte[] proof = PairingProof.Compute(offer.Code, nonce, spkiHash);
        return new PairStartOutcome(PairingStatus.Ok,
            new PairStartResponse(id, serverName, Convert.ToBase64String(spkiHash), Convert.ToBase64String(proof), Convert.ToBase64String(serverNonce)));
    }

    /// <summary>Result of verifying a code; on success the offer is consumed (unless fixed).</summary>
    internal readonly record struct Verified(PairingStatus Status, PairingRequest? Request, string? Role, int RetryAfterSeconds);

    /// <summary><c>pair/complete</c> step 1: checks the code. Counts wrong attempts and applies the blocks.</summary>
    public Verified Verify(PairCompleteRequest request, IPAddress? remote)
    {
        Verified result;
        string address = AddressText(remote);
        lock (_gate)
        {
            result = VerifyLocked(request, address);
        }

        ActivityChanged?.Invoke();
        return result;
    }

    private Verified VerifyLocked(PairCompleteRequest request, string address)
    {
        DateTimeOffset now = _time.GetUtcNow();
        IpState ip = Track(address, now);
        if (BlockedFor(ip, now) is { } retry)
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
        if (pending is null || pending.OfferId != offer.Id || !codeOk
            || !string.Equals(pending.Address, address, StringComparison.Ordinal)
            || !PairingProof.VerifySasCommitment(pending.SasCommitment, request.SasNonce))
        {
            return RecordFailure(offer, ip, now);
        }

        PairingProof.TryDecode(request.SasNonce, out byte[] sasNonce);
        string checkCode = PairingProof.ComputeSas(offer.Code, pending.ClientNonce, sasNonce, pending.ServerNonce, pending.SpkiHash, pending.DeviceName);
        var who = new PairingRequest(pending.DeviceName, pending.Platform, offer.Role, address, Math.Max(1, offer.Starts), checkCode);
        _pending.Remove(request.PairingId!);
        if (!offer.Fixed)
        {
            _offer = null;
            _pending.Clear();
        }

        return new Verified(PairingStatus.Ok, who, offer.Role, 0);
    }

    private Verified RecordFailure(Offer offer, IpState ip, DateTimeOffset now)
    {
        ip.WrongCodes++;
        ip.WrongThisOffer++;
        ip.Failures.Enqueue(now);
        Prune(ip.Failures, now);
        if (ip.Failures.Count >= MaxWrongPerWindow)
        {
            ip.BlockedUntil = now + BlockDuration;
            ip.Failures.Clear();
        }

        _failures.Enqueue(now);
        Prune(_failures, now);
        if (_failures.Count >= MaxWrongPerWindowGlobal)
        {
            _blockedUntil = now + BlockDuration;
            _failures.Clear();
        }

        offer.Wrong++;
        if (!offer.Fixed && (offer.Wrong >= MaxWrongPerOffer || ip.WrongThisOffer >= MaxWrongPerOfferPerIp))
        {
            if (offer.Wrong >= MaxWrongPerOffer)
            {
                _offer = null;
                _pending.Clear();
            }
            else
            {
                // One address burnt its attempts for this code: it is shut out until the offer ends; the real phone is not.
                ip.BlockedUntil = offer.ExpiresAt;
            }
        }

        return new Verified(PairingStatus.Unauthorized, null, null, 0);
    }

    private static void Prune(Queue<DateTimeOffset> queue, DateTimeOffset now)
    {
        while (queue.Count > 0 && now - queue.Peek() >= RateWindow)
        {
            queue.Dequeue();
        }
    }

    private IpState Track(string address, DateTimeOffset now)
    {
        if (!_ips.TryGetValue(address, out IpState? ip))
        {
            if (_ips.Count >= MaxTrackedAddresses)
            {
                foreach (string stale in _ips.Where(p => now - p.Value.LastAt > ActivityRetention).Select(p => p.Key).ToList())
                {
                    _ips.Remove(stale);
                }

                if (_ips.Count >= MaxTrackedAddresses)
                {
                    _ips.Remove(_ips.OrderBy(p => p.Value.LastAt).First().Key);
                }
            }

            ip = new IpState(address);
            _ips[address] = ip;
        }

        ip.LastAt = now;
        return ip;
    }

    private int? BlockedFor(IpState ip, DateTimeOffset now)
    {
        DateTimeOffset until = ip.BlockedUntil > _blockedUntil ? ip.BlockedUntil : _blockedUntil;
        if (now >= until)
        {
            return null;
        }

        return Math.Max(1, (int)Math.Ceiling((until - now).TotalSeconds));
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

    private static string AddressText(IPAddress? address) =>
        address is null ? "unknown" : ConnectionLimiter.Normalize(address).ToString();
}
