// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Pfc.Contracts;

namespace Pfc.Contracts.Tests;

public sealed class PairingTests
{
    private static readonly byte[] Nonce = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
    private static readonly byte[] Hash = SHA256.HashData([1, 2, 3]);

    [Fact]
    public void Proof_verifies_with_the_right_code()
    {
        byte[] proof = PairingProof.Compute("123456", Nonce, Hash);
        Assert.True(PairingProof.Verify("123456", Nonce, Hash, proof));
    }

    [Fact]
    public void Proof_is_deterministic_and_matches_a_known_vector()
    {
        // HMAC-SHA256(key="123456", data=nonce||hash), computed independently with HMACSHA256.
        using var hmac = new HMACSHA256("123456"u8.ToArray());
        byte[] expected = hmac.ComputeHash([.. Nonce, .. Hash]);
        Assert.Equal(expected, PairingProof.Compute("123456", Nonce, Hash));
    }

    [Fact]
    public void Wrong_code_fails()
    {
        byte[] proof = PairingProof.Compute("123456", Nonce, Hash);
        Assert.False(PairingProof.Verify("123457", Nonce, Hash, proof));
    }

    [Fact]
    public void Swapped_certificate_hash_fails()
    {
        byte[] proof = PairingProof.Compute("123456", Nonce, Hash);
        byte[] otherHash = SHA256.HashData([9, 9, 9]);
        Assert.False(PairingProof.Verify("123456", Nonce, otherHash, proof));
    }

    [Fact]
    public void Different_nonce_fails()
    {
        byte[] proof = PairingProof.Compute("123456", Nonce, Hash);
        byte[] other = [.. Nonce];
        other[0] ^= 1;
        Assert.False(PairingProof.Verify("123456", other, Hash, proof));
    }

    [Fact]
    public void Short_nonce_or_bad_hash_length_is_rejected()
    {
        byte[] proof = PairingProof.Compute("123456", Nonce.AsSpan(0, 8), Hash);
        Assert.False(PairingProof.Verify("123456", Nonce.AsSpan(0, 8), Hash, proof));
        Assert.False(PairingProof.Verify("123456", Nonce, Hash.AsSpan(0, 16), proof));
    }

    [Fact]
    public void String_overload_round_trips_base64()
    {
        string n = Convert.ToBase64String(Nonce);
        string h = Convert.ToBase64String(Hash);
        string p = Convert.ToBase64String(PairingProof.Compute("654321", Nonce, Hash));
        Assert.True(PairingProof.Verify("654321", n, h, p));
        Assert.False(PairingProof.Verify("654322", n, h, p));
        Assert.False(PairingProof.Verify("654321", n, h, "not base64!"));
    }

    [Fact]
    public void Generated_codes_and_nonces_are_well_formed()
    {
        for (int i = 0; i < 50; i++)
        {
            Assert.True(PairingProof.IsValidCode(PairingProof.NewCode()));
        }

        Assert.True(PairingProof.TryDecode(PairingProof.NewNonce(), out byte[] nonce));
        Assert.Equal(PairingProof.MinNonceLength, nonce.Length);
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12a456")]
    [InlineData("")]
    [InlineData(null)]
    public void Invalid_codes_are_rejected(string? code) => Assert.False(PairingProof.IsValidCode(code));

    [Fact]
    public void Spki_hash_of_a_certificate_is_sha256_of_its_public_key_info()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=test", key, HashAlgorithmName.SHA256);
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        Assert.Equal(SHA256.HashData(key.ExportSubjectPublicKeyInfo()), PairingProof.ComputeSpkiHash(cert));
    }

    [Fact]
    public void Qr_round_trips()
    {
        string spki = Convert.ToBase64String(Hash);
        var qr = new PairingQr("192.0.2.10", 8443, spki, "123456", "Sample server");
        string text = qr.Format();
        Assert.StartsWith("pfc://pair?", text, StringComparison.Ordinal);
        Assert.DoesNotContain('=', text.Split("spki=")[1].Split('&')[0]);
        Assert.True(PairingQr.TryParse(text, out PairingQr? parsed));
        Assert.Equal(qr, parsed);
    }

    [Fact]
    public void Qr_round_trips_ipv6_and_without_name()
    {
        var qr = new PairingQr("2001:db8::1", 8443, Convert.ToBase64String(Hash), "000042");
        Assert.True(PairingQr.TryParse(qr.Format(), out PairingQr? parsed));
        Assert.Equal(qr, parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://pair?host=a&port=1")]
    [InlineData("pfc://other?host=a&port=1")]
    [InlineData("pfc://pair?host=a&port=0&spki=AAAA&code=123456")]
    [InlineData("pfc://pair?host=a&port=8443&spki=AAAA&code=123456")]
    public void Qr_rejects_malformed_input(string text) => Assert.False(PairingQr.TryParse(text, out _));

    [Fact]
    public void Qr_rejects_bad_code()
    {
        string text = new PairingQr("192.0.2.10", 8443, Convert.ToBase64String(Hash), "123456").Format().Replace("123456", "12x456", StringComparison.Ordinal);
        Assert.False(PairingQr.TryParse(text, out _));
    }

    [Fact]
    public void Hash_comparison_ignores_base64_variant()
    {
        string std = Convert.ToBase64String(Hash);
        string url = PairingProof.ToBase64Url(Hash);
        Assert.True(PairingProof.HashesEqual(std, url));
        Assert.False(PairingProof.HashesEqual(std, Convert.ToBase64String(SHA256.HashData([7]))));
    }
}
