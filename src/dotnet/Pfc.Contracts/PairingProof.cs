// SPDX-License-Identifier: MIT
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Pfc.Contracts;

/// <summary>
/// Shared pairing cryptography so that the server and the app use the same code.
/// Proof = HMAC-SHA256(key = UTF-8 bytes of the 6-digit code, data = clientNonce ‖ spkiHash).
/// </summary>
public static class PairingProof
{
    /// <summary>Length in bytes of a SHA-256 SPKI hash.</summary>
    public const int SpkiHashLength = 32;

    /// <summary>Minimum length of the client nonce in bytes.</summary>
    public const int MinNonceLength = 16;

    /// <summary>SHA-256 of the certificate's SubjectPublicKeyInfo.</summary>
    public static byte[] ComputeSpkiHash(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo());
    }

    /// <summary>Computes the proof the server returns.</summary>
    public static byte[] Compute(string code, ReadOnlySpan<byte> clientNonce, ReadOnlySpan<byte> spkiHash)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        byte[] key = Encoding.UTF8.GetBytes(code);
        byte[] data = new byte[clientNonce.Length + spkiHash.Length];
        clientNonce.CopyTo(data);
        spkiHash.CopyTo(data.AsSpan(clientNonce.Length));
        return HMACSHA256.HashData(key, data);
    }

    /// <summary>Verifies a proof in constant time. False for a wrong code, nonce or swapped SPKI hash.</summary>
    public static bool Verify(string code, ReadOnlySpan<byte> clientNonce, ReadOnlySpan<byte> spkiHash, ReadOnlySpan<byte> proof)
    {
        if (string.IsNullOrEmpty(code) || clientNonce.Length < MinNonceLength || spkiHash.Length != SpkiHashLength)
        {
            return false;
        }

        byte[] expected = Compute(code, clientNonce, spkiHash);
        return CryptographicOperations.FixedTimeEquals(expected, proof);
    }

    /// <summary>String overload: nonce, hash and proof as base64 (standard or URL-safe, padded or not).</summary>
    public static bool Verify(string code, string clientNonce, string spkiHash, string proof)
    {
        return TryDecode(clientNonce, out byte[] n)
            && TryDecode(spkiHash, out byte[] h)
            && TryDecode(proof, out byte[] p)
            && Verify(code, n, h, p);
    }

    /// <summary>Generates a random client nonce (base64).</summary>
    public static string NewNonce() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(MinNonceLength));

    /// <summary>Generates a random 6-digit pairing code.</summary>
    public static string NewCode() =>
        RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>True if the string is exactly <see cref="ContractConstants.PairingCodeLength"/> ASCII digits.</summary>
    public static bool IsValidCode(string? code)
    {
        if (code is null || code.Length != ContractConstants.PairingCodeLength)
        {
            return false;
        }

        foreach (char c in code)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Compares two SPKI hashes (base64 in any variant) in constant time.</summary>
    public static bool HashesEqual(string a, string b) =>
        TryDecode(a, out byte[] x) && TryDecode(b, out byte[] y) && CryptographicOperations.FixedTimeEquals(x, y);

    /// <summary>Decodes standard or URL-safe base64, with or without padding.</summary>
    public static bool TryDecode(string? value, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        string s = value.Replace('-', '+').Replace('_', '/');
        s = s.PadRight(s.Length + ((4 - (s.Length % 4)) % 4), '=');
        try
        {
            bytes = Convert.FromBase64String(s);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>URL-safe base64 without padding.</summary>
    public static string ToBase64Url(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
