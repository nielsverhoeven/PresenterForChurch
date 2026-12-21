// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Pfc.Contracts;
using Pfc.Server;

namespace Pfc.Remote.Core.Tests;

public sealed class PairingTests
{
    private static PairingClient Client(string name = "Test phone") => new(new DeviceIdentity(name, Platforms.Android), TimeSpan.FromSeconds(5));

    [Fact]
    public async Task Qr_flow_pairs_and_the_token_works()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairingOffer offer = rig.Offer();

        PairedServer paired = await Client().PairWithQrAsync(offer.QrPayload);

        Assert.Equal("Test PfC", paired.Name);
        Assert.Equal("127.0.0.1", paired.Host);
        Assert.Equal(rig.Port, paired.Port);
        Assert.True(PairingProof.HashesEqual(rig.Spki, paired.SpkiHash));
        Assert.Equal(Roles.Remote, paired.Role);
        Assert.False(string.IsNullOrEmpty(paired.Token));
        Assert.Single(await rig.Server.ListDevicesAsync());
    }

    [Fact]
    public async Task Typed_code_flow_verifies_the_proof_pins_the_hash_and_pairs()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairingOffer offer = rig.Offer(Roles.Operator);

        PairedServer paired = await Client().PairWithCodeAsync(rig.Address, offer.Code);

        Assert.True(PairingProof.HashesEqual(rig.Spki, paired.SpkiHash));
        Assert.Equal(Roles.Operator, paired.Role);
        Assert.Single(await rig.Server.ListDevicesAsync());
    }

    [Fact]
    public async Task Typed_code_with_spaces_and_dashes_is_accepted()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairingOffer offer = rig.Offer();
        string spaced = $"{offer.Code[..3]} {offer.Code[3..]}";

        PairedServer paired = await Client().PairWithCodeAsync("https://" + rig.Address + "/", spaced);

        Assert.Equal(rig.Port, paired.Port);
    }

    [Fact]
    public async Task A_wrong_typed_code_fails_with_ProofInvalid_and_nothing_is_stored()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairingOffer offer = rig.Offer();
        string wrong = offer.Code == "000000" ? "111111" : "000000";

        PairingException ex = await Assert.ThrowsAsync<PairingException>(() => Client().PairWithCodeAsync(rig.Address, wrong));

        Assert.Equal(PairingFailure.ProofInvalid, ex.Failure);
        Assert.Empty(await rig.Server.ListDevicesAsync());
        Assert.True(rig.Server.IsPairingOpen); // the wrong code never reached complete: the offer is still usable
    }

    [Fact]
    public async Task Pairing_that_is_not_open_says_so()
    {
        await using ServerRig rig = await ServerRig.StartAsync();

        PairingException ex = await Assert.ThrowsAsync<PairingException>(() => Client().PairWithCodeAsync(rig.Address, "123456"));

        Assert.Equal(PairingFailure.NotOpen, ex.Failure);
    }

    [Fact]
    public async Task After_three_proofs_from_one_address_that_address_is_rate_limited_but_the_offer_stays_open()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairingOffer offer = rig.Offer();
        for (int i = 0; i < 3; i++)
        {
            PairingException wrong = await Assert.ThrowsAsync<PairingException>(() => Client().PairWithCodeAsync(rig.Address, "000000"));
            Assert.True(wrong.Failure is PairingFailure.ProofInvalid, wrong.Message);
        }

        PairingException ex = await Assert.ThrowsAsync<PairingException>(() => Client().PairWithCodeAsync(rig.Address, "000000"));

        Assert.Equal(PairingFailure.RateLimited, ex.Failure);
        Assert.True(rig.Server.IsPairingOpen);
        Assert.NotEmpty(offer.Code);
    }

    [Fact]
    public async Task The_phone_shows_the_same_check_code_as_the_operator_prompt_in_both_flows()
    {
        var seen = new List<PairingRequest>();
        await using ServerRig rig = await ServerRig.StartAsync(o => o.PairingApprover = (r, _) =>
        {
            seen.Add(r);
            return ValueTask.FromResult(true);
        });

        string? typed = null;
        PairingOffer offer = rig.Offer();
        await Client().PairWithCodeAsync(rig.Address, offer.Code, c => typed = c);
        string? scanned = null;
        PairingOffer offer2 = rig.Offer();
        await Client().PairWithQrAsync(offer2.QrPayload, c => scanned = c);

        Assert.Equal(2, seen.Count);
        Assert.Equal(seen[0].CheckCode, typed);
        Assert.Equal(seen[1].CheckCode, scanned);
        Assert.Matches(@"^\d{3} \d{3}$", typed!);
        Assert.Equal("Test phone", seen[0].DeviceName);
        Assert.Equal("127.0.0.1", seen[0].RemoteAddress);
    }

    [Fact]
    public async Task The_check_code_is_shown_before_the_request_that_waits_for_the_operator_is_sent()
    {
        var order = new List<string>();
        await using ServerRig rig = await ServerRig.StartAsync(o => o.PairingApprover = (_, _) =>
        {
            lock (order)
            {
                order.Add("approver");
            }

            return ValueTask.FromResult(true);
        });
        PairingOffer offer = rig.Offer();

        await Client().PairWithCodeAsync(rig.Address, offer.Code, _ =>
        {
            lock (order)
            {
                order.Add("check code");
            }
        });

        Assert.Equal(["check code", "approver"], order);
    }

    [Fact]
    public async Task Nobody_answering_on_the_pfc_computer_is_reported_as_that_and_not_as_a_refusal()
    {
        await using ServerRig rig = await ServerRig.StartAsync(o => o.PairingApprover = (_, _) => throw new TimeoutException());
        PairingOffer offer = rig.Offer();

        PairingException ex = await Assert.ThrowsAsync<PairingException>(() => Client().PairWithQrAsync(offer.QrPayload));

        Assert.Equal(PairingFailure.ApprovalTimeout, ex.Failure);
        Assert.Equal("Nobody answered on the PfC computer. Ask the operator to press Allow there, then try again.", PairingViewModel.Describe(ex));
    }

    [Fact]
    public async Task A_refusal_by_the_operator_is_still_a_refusal()
    {
        await using ServerRig rig = await ServerRig.StartAsync(o => o.PairingApprover = (_, _) => ValueTask.FromResult(false));
        PairingOffer offer = rig.Offer();

        PairingException ex = await Assert.ThrowsAsync<PairingException>(() => Client().PairWithQrAsync(offer.QrPayload));

        Assert.Equal(PairingFailure.Refused, ex.Failure);
    }

    [Fact]
    public async Task A_phone_that_talks_to_a_server_with_another_key_shows_another_check_code_than_the_real_server_computes()
    {
        // The attacker presents its own certificate to the phone. The phone computes its check code from the key it observed.
        const string code = "424242";
        string? shown = null;
        string[] spki = [string.Empty];
        var seenByServer = new List<string>();
        await using FakeServer fake = await FakeServer.StartAsync(async (ctx, path) =>
        {
            if (path == ApiPaths.PairComplete)
            {
                ctx.Response.StatusCode = 408;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.WriteAsync(JsonSerializer.Serialize(new ErrorResponse(ErrorCodes.ApprovalTimeout), PfcJsonContext.Default.ErrorResponse));
                return;
            }

            PairStartRequest req = (await JsonSerializer.DeserializeAsync(ctx.Request.Body, PfcJsonContext.Default.PairStartRequest))!;
            // The real server would compute its code from ITS key: here a fixed other key.
            seenByServer.Add(PairingProof.ComputeSas(code, Convert.FromBase64String(req.ClientNonce), new byte[16], new byte[16], SHA256.HashData([1]), req.DeviceName));
            byte[] proof = PairingProof.Compute(code, Convert.FromBase64String(req.ClientNonce), Convert.FromBase64String(spki[0]));
            await Reply(ctx, new PairStartResponse("p1", "Fake", spki[0], Convert.ToBase64String(proof), PairingProof.NewSasNonce()));
        });
        spki[0] = fake.Spki;

        PairingException ex = await Assert.ThrowsAsync<PairingException>(() => Client().PairWithCodeAsync(fake.Address, code, c => shown = c));

        Assert.Equal(PairingFailure.ApprovalTimeout, ex.Failure);
        Assert.NotNull(shown);
        Assert.NotEqual(seenByServer[0], shown);
    }


    [Fact]
    public async Task A_qr_for_a_different_key_is_rejected_by_pinning()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairingOffer offer = rig.Offer();
        Assert.True(PairingQr.TryParse(offer.QrPayload, out PairingQr? qr));
        string otherKey = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("another key")));
        string tampered = (qr! with { SpkiHash = otherKey }).Format();

        PairingException ex = await Assert.ThrowsAsync<PairingException>(() => Client().PairWithQrAsync(tampered));

        Assert.Equal(PairingFailure.PinMismatch, ex.Failure);
        Assert.Empty(await rig.Server.ListDevicesAsync());
    }

    [Fact]
    public async Task A_qr_with_a_wrong_code_is_refused_because_the_proof_does_not_verify()
    {
        await using ServerRig rig = await ServerRig.StartAsync();
        PairingOffer offer = rig.Offer();
        Assert.True(PairingQr.TryParse(offer.QrPayload, out PairingQr? qr));
        string tampered = (qr! with { Code = qr.Code == "000000" ? "111111" : "000000" }).Format();

        PairingException ex = await Assert.ThrowsAsync<PairingException>(() => Client().PairWithQrAsync(tampered));

        Assert.Equal(PairingFailure.ProofInvalid, ex.Failure);
        Assert.Empty(await rig.Server.ListDevicesAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("https://example.org/pair")]
    [InlineData("pfc://pair?host=a&port=1")]
    public async Task Text_that_is_not_a_pfc_qr_is_rejected(string text)
    {
        PairingException ex = await Assert.ThrowsAsync<PairingException>(() => Client().PairWithQrAsync(text));
        Assert.Equal(PairingFailure.InvalidQr, ex.Failure);
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("abcdef")]
    [InlineData("")]
    public async Task A_code_that_is_not_six_digits_is_rejected_before_any_network_call(string code)
    {
        PairingException ex = await Assert.ThrowsAsync<PairingException>(() => Client().PairWithCodeAsync("127.0.0.1:1", code));
        Assert.Equal(PairingFailure.InvalidCode, ex.Failure);
    }

    [Fact]
    public async Task An_unreachable_server_is_reported_as_unreachable()
    {
        PairingException ex = await Assert.ThrowsAsync<PairingException>(() => Client().PairWithCodeAsync("127.0.0.1:1", "123456"));
        Assert.Equal(PairingFailure.Unreachable, ex.Failure);
    }

    // ---- an attacker (or a broken server) in the middle: scripted with the fake server

    [Fact]
    public async Task A_proof_that_was_tampered_with_aborts_the_typed_flow()
    {
        const string code = "424242";
        string[] spki = [string.Empty];
        bool completeCalled = false;
        await using FakeServer fake = await FakeServer.StartAsync(async (ctx, path) =>
        {
            if (path == ApiPaths.PairComplete)
            {
                completeCalled = true;
                ctx.Response.StatusCode = 500;
                return;
            }

            PairStartRequest req = (await JsonSerializer.DeserializeAsync(ctx.Request.Body, PfcJsonContext.Default.PairStartRequest))!;
            byte[] proof = PairingProof.Compute(code, Convert.FromBase64String(req.ClientNonce), Convert.FromBase64String(spki[0]));
            proof[0] ^= 0xFF;
            await Reply(ctx, new PairStartResponse("p1", "Fake", spki[0], Convert.ToBase64String(proof), PairingProof.NewSasNonce()));
        });
        spki[0] = fake.Spki;

        PairingException ex = await Assert.ThrowsAsync<PairingException>(() => Client().PairWithCodeAsync(fake.Address, code));

        Assert.Equal(PairingFailure.ProofInvalid, ex.Failure);
        Assert.False(completeCalled, "the code must not be sent to a server that failed to prove itself");
    }

    [Fact]
    public async Task A_valid_proof_for_a_key_that_is_not_the_presented_certificate_is_rejected()
    {
        // A relay forwarding the real server's answer (valid proof, real key) while presenting its own certificate.
        const string code = "424242";
        string otherKey = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("the real server's key")));
        bool completeCalled = false;
        await using FakeServer fake = await FakeServer.StartAsync(async (ctx, path) =>
        {
            if (path == ApiPaths.PairComplete)
            {
                completeCalled = true;
                ctx.Response.StatusCode = 500;
                return;
            }

            PairStartRequest req = (await JsonSerializer.DeserializeAsync(ctx.Request.Body, PfcJsonContext.Default.PairStartRequest))!;
            byte[] proof = PairingProof.Compute(code, Convert.FromBase64String(req.ClientNonce), Convert.FromBase64String(otherKey));
            await Reply(ctx, new PairStartResponse("p1", "Fake", otherKey, Convert.ToBase64String(proof), PairingProof.NewSasNonce()));
        });

        PairingException ex = await Assert.ThrowsAsync<PairingException>(() => Client().PairWithCodeAsync(fake.Address, code));

        Assert.Equal(PairingFailure.PinMismatch, ex.Failure);
        Assert.False(completeCalled);
    }

    [Theory]
    [InlineData(401, PairingFailure.WrongCode)]
    [InlineData(404, PairingFailure.NotOpen)]
    [InlineData(403, PairingFailure.Refused)]
    [InlineData(429, PairingFailure.RateLimited)]
    [InlineData(500, PairingFailure.Unexpected)]
    public async Task Server_errors_on_complete_map_to_failures(int status, PairingFailure expected)
    {
        const string code = "424242";
        string[] spki = [string.Empty];
        await using FakeServer fake = await FakeServer.StartAsync(async (ctx, path) =>
        {
            if (path == ApiPaths.PairStart)
            {
                PairStartRequest req = (await JsonSerializer.DeserializeAsync(ctx.Request.Body, PfcJsonContext.Default.PairStartRequest))!;
                byte[] proof = PairingProof.Compute(code, Convert.FromBase64String(req.ClientNonce), Convert.FromBase64String(spki[0]));
                await Reply(ctx, new PairStartResponse("p1", "Fake", spki[0], Convert.ToBase64String(proof), PairingProof.NewSasNonce()));
                return;
            }

            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "application/json";
            await ctx.Response.WriteAsync(JsonSerializer.Serialize(new ErrorResponse("x", null, status == 429 ? 42 : null), PfcJsonContext.Default.ErrorResponse));
        });
        spki[0] = fake.Spki;

        PairingException ex = await Assert.ThrowsAsync<PairingException>(() => Client().PairWithCodeAsync(fake.Address, code));

        Assert.Equal(expected, ex.Failure);
        if (status == 429)
        {
            Assert.Equal(42, ex.RetryAfterSeconds);
        }
    }

    private static async Task Reply(HttpContext ctx, PairStartResponse response)
    {
        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsync(JsonSerializer.Serialize(response, PfcJsonContext.Default.PairStartResponse));
    }

    // ---- pieces

    [Theory]
    [InlineData("192.168.1.20", "192.168.1.20", 47800)]
    [InlineData("192.168.1.20:5000", "192.168.1.20", 5000)]
    [InlineData(" desk-pc.local ", "desk-pc.local", 47800)]
    [InlineData("https://desk-pc.local:47801/api", "desk-pc.local", 47801)]
    [InlineData("[::1]:4000", "::1", 4000)]
    [InlineData("[fe80::1]", "fe80::1", 47800)]
    [InlineData("fe80::1", "fe80::1", 47800)]
    public void Addresses_are_parsed(string text, string host, int port)
    {
        Assert.True(ServerAddress.TryParse(text, out string h, out int p));
        Assert.Equal(host, h);
        Assert.Equal(port, p);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("host:0")]
    [InlineData("host:99999")]
    [InlineData("host:abc")]
    [InlineData("two words")]
    [InlineData(":4000")]
    [InlineData("[::1")]
    [InlineData("[::1]x")]
    [InlineData("user@host")]
    [InlineData("bad_host!")]
    [InlineData("a;b")]
    [InlineData("host\u0007name")]
    public void Bad_addresses_are_refused(string text) => Assert.False(ServerAddress.TryParse(text, out _, out _));

    [Fact]
    public void PairedServer_round_trips_and_never_prints_its_token()
    {
        var server = new PairedServer("Hall", "10.0.0.5", 47800, Convert.ToBase64String(new byte[32]), "secret-token-value", "dev1", Roles.Remote);

        Assert.True(PairedServer.TryDeserialize(server.Serialize(), out PairedServer? back));
        Assert.Equal(server, back);
        Assert.DoesNotContain("secret-token-value", server.ToString(), StringComparison.Ordinal);
        Assert.False(PairedServer.TryDeserialize("{ not json", out _));
        Assert.False(PairedServer.TryDeserialize("{}", out _));
        Assert.Equal("wss://10.0.0.5:47800/api/v1/ws", server.WebSocketUri.ToString());
    }

    [Fact]
    public void The_pin_validator_accepts_only_the_pinned_key_and_ignores_name_chain_and_dates()
    {
        using var cert = FakeServer.CreateCertificate();
        using var other = FakeServer.CreateCertificate();
        string pin = SpkiPinValidator.ComputeHash(cert);

        var validator = new SpkiPinValidator(pin);
        Assert.True(validator.Validate(this, cert, null, System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors | System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch));
        Assert.False(validator.Rejected);
        Assert.False(validator.Validate(this, other, null, System.Net.Security.SslPolicyErrors.None));
        Assert.True(validator.Rejected);
        Assert.Equal(SpkiPinValidator.ComputeHash(other), validator.ObservedHash);
        Assert.False(validator.Validate(this, null, null, System.Net.Security.SslPolicyErrors.None));
        Assert.Throws<ArgumentException>(() => new SpkiPinValidator("not a hash"));
    }

    [Fact]
    public void The_provisional_validator_records_the_hash_and_accepts_anything()
    {
        using var cert = FakeServer.CreateCertificate();
        var provisional = SpkiPinValidator.Provisional();

        Assert.True(provisional.IsProvisional);
        Assert.True(provisional.Validate(this, cert, null, System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.Equal(SpkiPinValidator.ComputeHash(cert), provisional.ObservedHash);
    }

    [Fact]
    public void The_spki_hash_equals_the_one_the_contracts_compute()
    {
        using var cert = FakeServer.CreateCertificate();
        Assert.Equal(Convert.ToBase64String(PairingProof.ComputeSpkiHash(cert)), SpkiPinValidator.ComputeHash(cert));
    }
}
