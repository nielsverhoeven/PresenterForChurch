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

    /// <summary>Label that domain-separates the short authentication string from the proof.</summary>
    public const string SasLabel = "pfc-sas-v1";

    /// <summary>Length in bytes of the SAS nonce and of the server nonce.</summary>
    public const int SasNonceLength = 16;

    /// <summary>
    /// Short authentication string (SAS) both ends show to the humans, who compare it. Pairing is only as safe as that
    /// comparison; see <c>design/04-remote-control.md</c> and open point V-REM-5.
    /// <para>
    /// SAS = first six decimal digits of HMAC-SHA256(key = UTF-8 of the code, message = <see cref="SasLabel"/> ‖ lp(clientNonce) ‖
    /// lp(sasNonce) ‖ lp(serverNonce) ‖ lp(spkiHash the phone OBSERVED on the TLS connection) ‖ lp(device name UTF-8)), where
    /// lp(x) is a 2-byte big-endian length followed by x, and "first six digits" means the first 4 bytes read as a big-endian
    /// 31-bit integer modulo 10^6, zero-padded, shown as "123 456".
    /// </para>
    /// <para>
    /// The phone commits to <c>sasNonce</c> (SHA-256, in <c>pair/start</c>) and reveals it only in <c>pair/complete</c>, after the server
    /// has chosen <c>serverNonce</c>. Without that commitment a relaying attacker who cracked the code from the proof could grind
    /// a nonce until both SASs agree; with it, every attempt succeeds with probability 1 in 10^6.
    /// </para>
    /// </summary>
    public static string ComputeSas(string code, ReadOnlySpan<byte> clientNonce, ReadOnlySpan<byte> sasNonce,
        ReadOnlySpan<byte> serverNonce, ReadOnlySpan<byte> observedSpkiHash, string deviceName)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        ArgumentNullException.ThrowIfNull(deviceName);
        byte[] name = Encoding.UTF8.GetBytes(deviceName);
        byte[] label = Encoding.ASCII.GetBytes(SasLabel);
        using var message = new MemoryStream();
        message.Write(label);
        WriteField(message, clientNonce);
        WriteField(message, sasNonce);
        WriteField(message, serverNonce);
        WriteField(message, observedSpkiHash);
        WriteField(message, name);
        byte[] mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(code), message.ToArray());
        uint value = (System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(mac) & 0x7FFF_FFFFu) % 1_000_000u;
        return FormatSas(value);
    }

    /// <summary>Formats a SAS value (0..999999) as "123 456".</summary>
    public static string FormatSas(uint value)
    {
        string digits = (value % 1_000_000u).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        return digits[..3] + " " + digits[3..];
    }

    private static void WriteField(MemoryStream stream, ReadOnlySpan<byte> field)
    {
        Span<byte> length = stackalloc byte[2];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(length, checked((ushort)field.Length));
        stream.Write(length);
        stream.Write(field);
    }

    /// <summary>Generates a random SAS nonce or server nonce (base64).</summary>
    public static string NewSasNonce() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(SasNonceLength));

    /// <summary>Commitment to a SAS nonce: base64 of SHA-256(nonce).</summary>
    public static string ComputeSasCommitment(ReadOnlySpan<byte> sasNonce) => Convert.ToBase64String(SHA256.HashData(sasNonce));

    /// <summary>Checks a revealed SAS nonce against its commitment in constant time.</summary>
    public static bool VerifySasCommitment(string? commitment, string? sasNonce) =>
        TryDecode(commitment, out byte[] c)
        && TryDecode(sasNonce, out byte[] n)
        && n.Length == SasNonceLength
        && CryptographicOperations.FixedTimeEquals(c, SHA256.HashData(n));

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
