// SPDX-License-Identifier: GPL-3.0-only
using System.Net.Http;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using Pfc.Contracts;

namespace Pfc.Remote.Core;

/// <summary>
/// Certificate validation by public-key pinning. The server uses a self-signed certificate, so name, chain and dates mean
/// nothing: the only question is whether the SHA-256 of the certificate's SubjectPublicKeyInfo equals the pin that was
/// stored at pairing. One class serves <see cref="SocketsHttpHandler"/> (HTTPS) and <see cref="ClientWebSocket"/> (WSS) on
/// every platform, so the same code runs on Android and iOS.
/// </summary>
/// <remarks>
/// <see cref="Provisional"/> creates a validator that accepts any certificate and only records its hash. It exists for
/// exactly one call: <c>pair/start</c> of the typed-code flow, whose response is then verified with an HMAC proof
/// (<see cref="PairingProof"/>) before anything secret is sent. Never use it for anything else.
/// </remarks>
public sealed class SpkiPinValidator
{
    private readonly string? _pin;
    private volatile string? _observed;
    private volatile bool _rejected;

    /// <summary>Creates a validator that accepts only the certificate whose SPKI hash is <paramref name="pinBase64"/>.</summary>
    /// <param name="pinBase64">Base64 (standard or URL-safe) SHA-256 of the SubjectPublicKeyInfo.</param>
    public SpkiPinValidator(string pinBase64)
    {
        ArgumentException.ThrowIfNullOrEmpty(pinBase64);
        if (!PairingProof.TryDecode(pinBase64, out byte[] bytes) || bytes.Length != PairingProof.SpkiHashLength)
        {
            throw new ArgumentException("The pin is not a base64 SHA-256 hash.", nameof(pinBase64));
        }

        _pin = Convert.ToBase64String(bytes);
    }

    private SpkiPinValidator()
    {
    }

    /// <summary>A validator that accepts any certificate and records its hash. Only for the typed-code <c>pair/start</c> call.</summary>
    public static SpkiPinValidator Provisional() => new();

    /// <summary>True when this validator accepts any certificate (see <see cref="Provisional"/>).</summary>
    public bool IsProvisional => _pin is null;

    /// <summary>SPKI hash (base64) of the certificate seen in the latest handshake; null before the first one.</summary>
    public string? ObservedHash => _observed;

    /// <summary>True when the latest handshake presented a certificate that did not match the pin.</summary>
    public bool Rejected => _rejected;

    /// <summary>SHA-256 of the certificate's SubjectPublicKeyInfo as base64.</summary>
    public static string ComputeHash(X509Certificate certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        if (certificate is X509Certificate2 c2)
        {
            return Convert.ToBase64String(PairingProof.ComputeSpkiHash(c2));
        }

        using var copy = new X509Certificate2(certificate);
        return Convert.ToBase64String(PairingProof.ComputeSpkiHash(copy));
    }

    /// <summary>Compares the certificate's hash with the pin in constant time. Name, chain and validity errors are ignored on purpose.</summary>
    public bool IsMatch(X509Certificate? certificate)
    {
        if (certificate is null)
        {
            _rejected = true;
            return false;
        }

        string hash;
        try
        {
            hash = ComputeHash(certificate);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            _rejected = true;
            return false;
        }

        _observed = hash;
        if (_pin is null)
        {
            return true;
        }

        bool ok = PairingProof.HashesEqual(hash, _pin);
        _rejected = !ok;
        return ok;
    }

    /// <summary><see cref="RemoteCertificateValidationCallback"/> shape, for <c>SslClientAuthenticationOptions</c> and <c>ClientWebSocketOptions</c>.</summary>
    public bool Validate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors sslPolicyErrors) =>
        IsMatch(certificate);

    /// <summary>Shape of <c>HttpClientHandler.ServerCertificateCustomValidationCallback</c>.</summary>
    public bool ValidateHttp(HttpRequestMessage request, X509Certificate2? certificate, X509Chain? chain, SslPolicyErrors sslPolicyErrors) =>
        IsMatch(certificate);

    /// <summary>Installs the validator on a handler (and disables proxies: the server is on the LAN).</summary>
    public SocketsHttpHandler Configure(SocketsHttpHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        handler.UseProxy = false;
        handler.AllowAutoRedirect = false; // a redirect would send the request (and the token) to a host that was never pinned
        handler.SslOptions.RemoteCertificateValidationCallback = Validate;
        return handler;
    }

    /// <summary>Installs the validator on a WebSocket client (and disables proxies).</summary>
    public ClientWebSocketOptions Configure(ClientWebSocketOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Proxy = null;
        options.RemoteCertificateValidationCallback = Validate;
        return options;
    }
}
