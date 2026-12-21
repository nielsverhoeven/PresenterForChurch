// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Pfc.Contracts;

namespace Pfc.Remote.Core;

/// <summary>Why pairing failed. The UI maps each value to a localised message.</summary>
public enum PairingFailure
{
    /// <summary>The scanned text is not a PfC pairing code.</summary>
    InvalidQr,

    /// <summary>The address could not be parsed.</summary>
    InvalidAddress,

    /// <summary>The code is not six digits.</summary>
    InvalidCode,

    /// <summary>The server could not be reached.</summary>
    Unreachable,

    /// <summary>The server could not prove that it knows the typed code: wrong code, or not the PfC you think it is. Nothing was stored.</summary>
    ProofInvalid,

    /// <summary>The certificate presented does not match the pinned hash (for example a changed or intercepted connection).</summary>
    PinMismatch,

    /// <summary>The server rejected the code.</summary>
    WrongCode,

    /// <summary>Too many attempts; try again after <see cref="PairingException.RetryAfterSeconds"/>.</summary>
    RateLimited,

    /// <summary>The operator has not opened pairing (or the code expired).</summary>
    NotOpen,

    /// <summary>The operator refused this device.</summary>
    Refused,

    /// <summary>The server did not answer in time.</summary>
    Timeout,

    /// <summary>Nobody pressed Allow or Deny on the PfC computer in time (the server answered <c>approval_timeout</c>).</summary>
    ApprovalTimeout,

    /// <summary>Anything else (unexpected answer).</summary>
    Unexpected,
}

/// <summary>Pairing failed; <see cref="Failure"/> says why. The message is for logs, not for users.</summary>
public sealed class PairingException : Exception
{
    /// <summary>Creates the exception.</summary>
    public PairingException(PairingFailure failure, string message, int? retryAfterSeconds = null, Exception? inner = null)
        : base(message, inner)
    {
        Failure = failure;
        RetryAfterSeconds = retryAfterSeconds;
    }

    /// <summary>Why pairing failed.</summary>
    public PairingFailure Failure { get; }

    /// <summary>For <see cref="PairingFailure.RateLimited"/>: seconds to wait.</summary>
    public int? RetryAfterSeconds { get; }
}

/// <summary>
/// Pairs this device with a PfC instance and returns a <see cref="PairedServer"/>. Two flows, neither with trust on first use:
/// <list type="bullet">
/// <item><b>QR</b> (<c>pfc://pair?...</c>): the SPKI hash comes from the QR code, so every call is pinned from the start.</item>
/// <item><b>Typed code</b>: <c>pair/start</c> is the only call that accepts the certificate provisionally; its answer must
/// carry a valid HMAC proof keyed with the typed code <i>and</i> the announced hash must be the hash of the certificate that was
/// actually presented. Only then is the hash pinned and the code sent, over a pinned connection.</item>
/// </list>
/// In both flows the proof is not enough on its own (anyone who sees a proof can crack the 6-digit code offline), so the phone also
/// computes a check code (<see cref="PairingProof.ComputeSas"/>) from the key it observed and shows it to the user, who confirms
/// that the PfC computer shows the same one before pressing Allow there.
/// </summary>
public sealed class PairingClient
{
    private readonly DeviceIdentity _device;
    private readonly TimeSpan _timeout;

    /// <summary>Creates a client.</summary>
    /// <param name="device">Name and platform sent to the operator.</param>
    /// <param name="timeout">Per-request timeout.</param>
    public PairingClient(DeviceIdentity device, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        _device = device;
        _timeout = timeout ?? TimeSpan.FromSeconds(10);
    }

    /// <summary>Pairs using the text of a scanned QR code.</summary>
    public Task<PairedServer> PairWithQrAsync(string qrPayload, CancellationToken cancellationToken = default) =>
        PairWithQrAsync(qrPayload, null, cancellationToken);

    /// <summary>Pairs using the text of a scanned QR code.</summary>
    /// <param name="qrPayload">The scanned text.</param>
    /// <param name="checkCodeReady">Called with the check code ("123 456") the phone must show while it waits for the operator, before the request that waits is sent.</param>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    public async Task<PairedServer> PairWithQrAsync(string qrPayload, Action<string>? checkCodeReady, CancellationToken cancellationToken = default)
    {
        if (!PairingQr.TryParse(qrPayload, out PairingQr? qr))
        {
            throw new PairingException(PairingFailure.InvalidQr, "Not a PfC pairing code.");
        }

        var validator = new SpkiPinValidator(qr.SpkiHash);
        Uri baseUri = BaseUri(qr.Host, qr.Port, PairingFailure.InvalidQr);
        using HttpClient http = CreateClient(validator, baseUri, waitsForOperator: true);
        var attempt = new Attempt(_device);
        PairStartResponse start = await StartAsync(http, validator, attempt, cancellationToken).ConfigureAwait(false);

        // The QR already carries the hash and the code, and the connection is pinned, so the proof is a consistency check:
        // it also catches a QR that was assembled from the wrong parts.
        if (!PairingProof.HashesEqual(start.SpkiHash, qr.SpkiHash))
        {
            throw new PairingException(PairingFailure.PinMismatch, "The server announced a different key than the QR code.");
        }

        if (!PairingProof.Verify(qr.Code, attempt.ClientNonce, start.SpkiHash, start.Proof))
        {
            throw new PairingException(PairingFailure.ProofInvalid, "The server could not prove that it knows the code.");
        }

        string checkCode = attempt.CheckCode(qr.Code, start, validator.ObservedHash ?? qr.SpkiHash);
        checkCodeReady?.Invoke(checkCode);
        PairCompleteResponse done = await CompleteAsync(http, validator, attempt.Complete(start.PairingId, qr.Code), cancellationToken).ConfigureAwait(false);
        return new PairedServer(start.ServerName, qr.Host, qr.Port, qr.SpkiHash, done.Token, done.DeviceId, done.Role);
    }

    /// <summary>Pairs using an address and the code the operator reads from the PfC screen.</summary>
    public Task<PairedServer> PairWithCodeAsync(string address, string code, CancellationToken cancellationToken = default) =>
        PairWithCodeAsync(address, code, null, cancellationToken);

    /// <summary>Pairs using an address and the code the operator reads from the PfC screen.</summary>
    /// <param name="address">Host and optional port.</param>
    /// <param name="code">The six digits.</param>
    /// <param name="checkCodeReady">Called with the check code ("123 456") the phone must show while it waits for the operator, before the request that waits is sent.</param>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    public async Task<PairedServer> PairWithCodeAsync(string address, string code, Action<string>? checkCodeReady, CancellationToken cancellationToken = default)
    {
        if (!ServerAddress.TryParse(address, out string host, out int port))
        {
            throw new PairingException(PairingFailure.InvalidAddress, "Invalid address.");
        }

        string cleaned = new((code ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
        if (!PairingProof.IsValidCode(cleaned))
        {
            throw new PairingException(PairingFailure.InvalidCode, "The code must be six digits.");
        }

        Uri baseUri = BaseUri(host, port, PairingFailure.InvalidAddress);

        // Step 1: the one provisional call. Nothing secret is sent: a device name, a random nonce and a commitment.
        var attempt = new Attempt(_device);
        var provisional = SpkiPinValidator.Provisional();
        PairStartResponse start;
        using (HttpClient first = CreateClient(provisional, baseUri))
        {
            start = await StartAsync(first, provisional, attempt, cancellationToken).ConfigureAwait(false);
        }

        // Step 2: the server must prove, with the code, that it holds the key it announced, and that key must be the
        // one in the certificate it actually presented. Otherwise abort: nothing is pinned or stored.
        if (provisional.ObservedHash is null || !PairingProof.HashesEqual(start.SpkiHash, provisional.ObservedHash))
        {
            throw new PairingException(PairingFailure.PinMismatch, "The announced key is not the key of the presented certificate.");
        }

        if (!PairingProof.Verify(cleaned, attempt.ClientNonce, start.SpkiHash, start.Proof))
        {
            throw new PairingException(PairingFailure.ProofInvalid, "The server could not prove that it knows the code.");
        }

        // Step 3: pin and complete over a pinned connection. The code leaves the phone only now. The proof cannot tell a
        // relaying attacker who cracked the code from the real PfC, so the human compares the check code (see PairingProof.ComputeSas).
        PairingProof.TryDecode(start.SpkiHash, out byte[] pinnedHash);
        string pinnedText = Convert.ToBase64String(pinnedHash);
        var pinned = new SpkiPinValidator(pinnedText);
        string checkCode = attempt.CheckCode(cleaned, start, provisional.ObservedHash);
        checkCodeReady?.Invoke(checkCode);
        using HttpClient second = CreateClient(pinned, baseUri, waitsForOperator: true);
        PairCompleteResponse done = await CompleteAsync(second, pinned, attempt.Complete(start.PairingId, cleaned), cancellationToken).ConfigureAwait(false);
        return new PairedServer(start.ServerName, host, port, pinnedText, done.Token, done.DeviceId, done.Role);
    }

    private static Uri BaseUri(string host, int port, PairingFailure whenInvalid)
    {
        try
        {
            return new UriBuilder("https", host, port).Uri;
        }
        catch (UriFormatException ex)
        {
            throw new PairingException(whenInvalid, "The address is not usable.", inner: ex);
        }
    }

    /// <summary>The phone's side of one pairing attempt: nonces and the values behind the check code.</summary>
    private sealed class Attempt
    {
        private readonly string _name;
        private readonly string _platform;
        private readonly string _sasNonce = PairingProof.NewSasNonce();

        public Attempt(DeviceIdentity device)
        {
            _name = DeviceNames.Sanitize(device.Name, "Phone");
            _platform = device.Platform;
        }

        public string ClientNonce { get; } = PairingProof.NewNonce();

        public PairStartRequest StartRequest
        {
            get
            {
                PairingProof.TryDecode(_sasNonce, out byte[] nonce);
                return new PairStartRequest(_name, _platform, ClientNonce, PairingProof.ComputeSasCommitment(nonce));
            }
        }

        public PairCompleteRequest Complete(string pairingId, string code) => new(pairingId, code, _sasNonce);

        /// <summary>The check code from what this phone actually observed: the key of the TLS connection, not the one the server announced.</summary>
        public string CheckCode(string code, PairStartResponse start, string observedSpkiHash)
        {
            if (!PairingProof.TryDecode(ClientNonce, out byte[] clientNonce) || !PairingProof.TryDecode(_sasNonce, out byte[] sasNonce)
                || !PairingProof.TryDecode(start.ServerNonce, out byte[] serverNonce) || serverNonce.Length != PairingProof.SasNonceLength
                || !PairingProof.TryDecode(observedSpkiHash, out byte[] spki) || spki.Length != PairingProof.SpkiHashLength)
            {
                throw new PairingException(PairingFailure.Unexpected, "Unexpected pair/start response.");
            }

            return PairingProof.ComputeSas(code, clientNonce, sasNonce, serverNonce, spki, _name);
        }
    }

    private static async Task<PairStartResponse> StartAsync(HttpClient http, SpkiPinValidator validator, Attempt attempt, CancellationToken ct)
    {
        (HttpStatusCode status, string body, ErrorResponse? error) = await PostAsync(http, validator, ApiPaths.PairStart, attempt.StartRequest, PfcJsonContext.Default.PairStartRequest, ct).ConfigureAwait(false);
        if (status != HttpStatusCode.OK)
        {
            throw Map(status, error, body);
        }

        PairStartResponse? response = TryParse(body, PfcJsonContext.Default.PairStartResponse);
        if (response is null || string.IsNullOrEmpty(response.PairingId) || !PairingProof.TryDecode(response.SpkiHash, out byte[] hash)
            || hash.Length != PairingProof.SpkiHashLength
            || !PairingProof.TryDecode(response.ServerNonce, out byte[] serverNonce) || serverNonce.Length != PairingProof.SasNonceLength)
        {
            throw new PairingException(PairingFailure.Unexpected, "Unexpected pair/start response.");
        }

        return response;
    }

    private static async Task<PairCompleteResponse> CompleteAsync(HttpClient http, SpkiPinValidator validator, PairCompleteRequest request, CancellationToken ct)
    {
        (HttpStatusCode status, string body, ErrorResponse? error) = await PostAsync(http, validator, ApiPaths.PairComplete,
            request, PfcJsonContext.Default.PairCompleteRequest, ct).ConfigureAwait(false);
        if (status != HttpStatusCode.OK)
        {
            throw Map(status, error, body);
        }

        PairCompleteResponse? response = TryParse(body, PfcJsonContext.Default.PairCompleteResponse);
        if (response is null || string.IsNullOrEmpty(response.Token) || !Roles.IsValid(response.Role))
        {
            throw new PairingException(PairingFailure.Unexpected, "Unexpected pair/complete response.");
        }

        return response;
    }

    private static async Task<(HttpStatusCode Status, string Body, ErrorResponse? Error)> PostAsync<T>(
        HttpClient http, SpkiPinValidator validator, string path, T body, JsonTypeInfo<T> info, CancellationToken ct)
    {
        try
        {
            using var content = new StringContent(JsonSerializer.Serialize(body, info), Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await http.PostAsync(path, content, ct).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            ErrorResponse? error = response.IsSuccessStatusCode ? null : TryParse(text, PfcJsonContext.Default.ErrorResponse);
            if (error is not null && response.Headers.RetryAfter?.Delta is { } delta && error.RetryAfterSeconds is null)
            {
                error = error with { RetryAfterSeconds = (int)delta.TotalSeconds };
            }

            return (response.StatusCode, text, error);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new PairingException(PairingFailure.Timeout, "The server did not answer in time.");
        }
        catch (HttpRequestException ex)
        {
            throw new PairingException(validator.Rejected ? PairingFailure.PinMismatch : PairingFailure.Unreachable,
                validator.Rejected ? "The certificate does not match the pinned key." : "The server could not be reached.", inner: ex);
        }
    }

    private static T? TryParse<T>(string json, JsonTypeInfo<T> info) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(json, info);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static PairingException Map(HttpStatusCode status, ErrorResponse? error, string body)
    {
        _ = body;
        return status switch
        {
            HttpStatusCode.TooManyRequests => new PairingException(PairingFailure.RateLimited, "Too many attempts.", error?.RetryAfterSeconds ?? 60),
            HttpStatusCode.NotFound => new PairingException(PairingFailure.NotOpen, "Pairing is not open."),
            HttpStatusCode.Forbidden => new PairingException(PairingFailure.Refused, "The operator refused this device."),
            HttpStatusCode.RequestTimeout => new PairingException(PairingFailure.ApprovalTimeout, "Nobody answered the pairing prompt."),
            HttpStatusCode.Unauthorized => new PairingException(PairingFailure.WrongCode, "Wrong or expired code."),
            HttpStatusCode.BadRequest => new PairingException(PairingFailure.Unexpected, "The server rejected the request."),
            _ => new PairingException(PairingFailure.Unexpected, $"Unexpected status {(int)status}."),
        };
    }

    /// <summary>
    /// How long pair/complete may take: the server holds that request open while the operator
    /// decides to allow the device (the desktop app answers after 60 s; the server gives up after 75 s with 408; the default here is 90 s).
    /// </summary>
    private TimeSpan ApprovalTimeout => _timeout * 9;

    private HttpClient CreateClient(SpkiPinValidator validator, Uri baseAddress, bool waitsForOperator = false)
    {
        SocketsHttpHandler handler = validator.Configure(new SocketsHttpHandler { ConnectTimeout = _timeout });
        TimeSpan timeout = waitsForOperator ? ApprovalTimeout : _timeout;
        return new HttpClient(handler, disposeHandler: true) { BaseAddress = baseAddress, Timeout = timeout };
    }
}
