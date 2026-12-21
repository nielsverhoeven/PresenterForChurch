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

    // ------------------------------------------------------------------ short authentication string

    private static readonly byte[] ClientNonce = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
    private static readonly byte[] SasNonce = Enumerable.Range(16, 16).Select(i => (byte)i).ToArray();
    private static readonly byte[] ServerNonce = Enumerable.Range(32, 16).Select(i => (byte)i).ToArray();

    [Fact]
    public void Sas_matches_a_known_vector_computed_independently()
    {
        // HMAC-SHA256(key = "123456", "pfc-sas-v1" || lp(clientNonce) || lp(sasNonce) || lp(serverNonce) || lp(spki) || lp("Sample phone")),
        // lp = 2-byte big-endian length + bytes; first 4 bytes as a 31-bit big-endian integer, modulo 10^6. Verified with Python's hmac/hashlib:
        // mac = c4230ffebdefaf35e59b9709610032fd4442f46363bed55027a80cfb4f770744 -> 148542.
        Assert.Equal("148 542", PairingProof.ComputeSas("123456", ClientNonce, SasNonce, ServerNonce, Hash, "Sample phone"));
    }

    [Fact]
    public void Sas_differs_when_the_phone_observed_another_key()
    {
        byte[] other = SHA256.HashData([9, 9, 9]);
        Assert.Equal("849 689", PairingProof.ComputeSas("123456", ClientNonce, SasNonce, ServerNonce, other, "Sample phone"));
        Assert.NotEqual(
            PairingProof.ComputeSas("123456", ClientNonce, SasNonce, ServerNonce, Hash, "Sample phone"),
            PairingProof.ComputeSas("123456", ClientNonce, SasNonce, ServerNonce, other, "Sample phone"));
    }

    [Theory]
    [InlineData("name")]
    [InlineData("code")]
    [InlineData("client")]
    [InlineData("sas")]
    [InlineData("server")]
    public void Sas_depends_on_every_input(string what)
    {
        string baseline = PairingProof.ComputeSas("123456", ClientNonce, SasNonce, ServerNonce, Hash, "Sample phone");
        static byte[] Flip(byte[] v) => [.. v.Select((b, i) => i == 0 ? (byte)(b ^ 1) : b)];
        string changed = what switch
        {
            "name" => PairingProof.ComputeSas("123456", ClientNonce, SasNonce, ServerNonce, Hash, "Sample phonf"),
            "code" => PairingProof.ComputeSas("123457", ClientNonce, SasNonce, ServerNonce, Hash, "Sample phone"),
            "client" => PairingProof.ComputeSas("123456", Flip(ClientNonce), SasNonce, ServerNonce, Hash, "Sample phone"),
            "sas" => PairingProof.ComputeSas("123456", ClientNonce, Flip(SasNonce), ServerNonce, Hash, "Sample phone"),
            _ => PairingProof.ComputeSas("123456", ClientNonce, SasNonce, Flip(ServerNonce), Hash, "Sample phone"),
        };

        // One in a million to collide; the chosen vectors do not.
        Assert.NotEqual(baseline, changed);
    }

    [Fact]
    public void Sas_fields_are_length_prefixed_so_moving_bytes_between_fields_changes_the_result()
    {
        byte[] a = [.. ClientNonce, 1];
        byte[] b = ClientNonce;
        Assert.NotEqual(
            PairingProof.ComputeSas("123456", a, SasNonce, ServerNonce, Hash, "x"),
            PairingProof.ComputeSas("123456", b, [1, .. SasNonce], ServerNonce, Hash, "x"));
    }

    [Fact]
    public void Sas_is_formatted_as_two_groups_of_three_digits()
    {
        Assert.Equal("000 042", PairingProof.FormatSas(42));
        Assert.Equal("999 999", PairingProof.FormatSas(999_999));
        Assert.Matches(@"^\d{3} \d{3}$", PairingProof.ComputeSas("000000", ClientNonce, SasNonce, ServerNonce, Hash, "n"));
    }

    [Fact]
    public void The_sas_commitment_binds_the_nonce()
    {
        string nonce = PairingProof.NewSasNonce();
        PairingProof.TryDecode(nonce, out byte[] bytes);
        string commitment = PairingProof.ComputeSasCommitment(bytes);

        Assert.True(PairingProof.VerifySasCommitment(commitment, nonce));
        Assert.False(PairingProof.VerifySasCommitment(commitment, PairingProof.NewSasNonce()));
        Assert.False(PairingProof.VerifySasCommitment(commitment, null));
        Assert.False(PairingProof.VerifySasCommitment(null, nonce));
        Assert.False(PairingProof.VerifySasCommitment(commitment, Convert.ToBase64String(bytes[..8])));
    }

    // ------------------------------------------------------------------ device names and hostile QR codes

    [Theory]
    [InlineData("Pixel 7", "Pixel 7")]
    [InlineData("  Pixel   7  ", "Pixel 7")]
    [InlineData("Pi\u202Exel\u200B 7\u0007", "Pixel 7")]
    [InlineData("Line\nbreak\rname", "Linebreakname")]
    [InlineData("\u202E\u2066", "Unknown device")]
    [InlineData("", "Unknown device")]
    [InlineData(null, "Unknown device")]
    public void Device_names_lose_control_and_bidi_characters(string? input, string expected) =>
        Assert.Equal(expected, DeviceNames.Sanitize(input));

    [Fact]
    public void Device_names_are_limited_and_never_cut_inside_a_surrogate_pair()
    {
        string name = DeviceNames.Sanitize(new string('x', 39) + "\U0001F600\U0001F600\U0001F600");
        Assert.Equal(DeviceNames.MaxLength, System.Globalization.StringInfo.ParseCombiningCharacters(name).Length);
        _ = new System.Text.UTF8Encoding(false, true).GetBytes(name); // throws on a lone surrogate
        Assert.Equal(name, DeviceNames.Sanitize(name));
    }

    [Theory]
    [InlineData("pfc://pair?host=evil.example%2Fpath&port=47800&spki=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA&code=123456")]
    [InlineData("pfc://pair?host=a%20b&port=47800&spki=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA&code=123456")]
    [InlineData("pfc://pair?host=user%40host&port=47800&spki=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA&code=123456")]
    [InlineData("pfc://pair?host=%00&port=47800&spki=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA&code=123456")]
    [InlineData("pfc://pair?host=%5B%5D&port=47800&spki=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA&code=123456")]
    [InlineData("pfc://pair?host=a..b&port=47800&spki=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA&code=123456")]
    public void Qr_rejects_a_host_that_is_not_a_host_name_or_address(string text) => Assert.False(PairingQr.TryParse(text, out _));
}
