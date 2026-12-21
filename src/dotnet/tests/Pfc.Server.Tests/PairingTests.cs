// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Text.Json;
using Pfc.Contracts;

namespace Pfc.Server.Tests;

/// <summary>B09 AC8 and the pairing rules of design 04.</summary>
public sealed class PairingTests
{
    private static PairStartRequest NewStart(string name = "Phone") => new(name, Platforms.Android, PairingProof.NewNonce());

    [Fact]
    public async Task Happy_path_typed_code_verifies_the_proof_pins_the_spki_and_returns_a_token_once()
    {
        await using var f = await ServerFixture.StartAsync();
        PairedDevice? paired = null;
        f.Server.DevicePaired += d => paired = d;
        PairingOffer offer = f.Server.BeginPairing();
        Assert.Equal(6, offer.Code.Length);
        Assert.Equal(f.Time.GetUtcNow() + TimeSpan.FromMinutes(2), offer.ExpiresAt);

        Paired p = await f.PairWithCodeAsync(offer.Code, "Kitchen phone");

        Assert.Equal(Roles.Remote, p.Role);
        Assert.False(string.IsNullOrEmpty(p.Token));
        Assert.NotNull(paired);
        Assert.Equal("Kitchen phone", paired.Name);
        Assert.Equal(p.DeviceId, paired.Id);
        PairedDevice stored = Assert.Single(await f.Server.ListDevicesAsync());
        Assert.True(stored.IsActive);
        // The token authenticates, and is not stored in the clear.
        using var http = f.Http(p.Token);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(ApiPaths.State)).Status);
    }

    [Fact]
    public async Task Qr_payload_carries_host_port_spki_and_code_and_pins_without_a_proof()
    {
        await using var f = await ServerFixture.StartAsync();
        PairingOffer offer = f.Server.BeginPairing(Roles.Operator);

        Assert.True(PairingQr.TryParse(offer.QrPayload, out PairingQr? qr));
        Assert.Equal("127.0.0.1", qr.Host);
        Assert.Equal(f.Server.Endpoint!.Port, qr.Port);
        Assert.Equal(offer.Code, qr.Code);
        Assert.True(PairingProof.HashesEqual(qr.SpkiHash, f.Spki));

        // Scanning: the SPKI comes from the QR, so pinning works before any proof.
        using var http = new PinnedHttp(new Uri($"https://{qr.Host}:{qr.Port}"), qr.SpkiHash);
        var start = await http.PostAsync(ApiPaths.PairStart, NewStart(), PfcJsonContext.Default.PairStartRequest);
        PairStartResponse sr = JsonSerializer.Deserialize(start.Body, PfcJsonContext.Default.PairStartResponse)!;
        var complete = await http.PostAsync(ApiPaths.PairComplete, new PairCompleteRequest(sr.PairingId, qr.Code), PfcJsonContext.Default.PairCompleteRequest);
        Assert.Equal(HttpStatusCode.OK, complete.Status);
        Assert.Equal(Roles.Operator, JsonSerializer.Deserialize(complete.Body, PfcJsonContext.Default.PairCompleteResponse)!.Role);
    }

    [Fact]
    public async Task A_wrong_certificate_pin_is_rejected()
    {
        await using var f = await ServerFixture.StartAsync();
        f.Server.BeginPairing();
        string wrong = Convert.ToBase64String(new byte[32]);
        using var http = f.Http(pin: wrong);

        await Assert.ThrowsAsync<HttpRequestException>(() => http.PostAsync(ApiPaths.PairStart, NewStart(), PfcJsonContext.Default.PairStartRequest));
    }

    [Fact]
    public async Task The_proof_does_not_verify_with_another_code()
    {
        await using var f = await ServerFixture.StartAsync();
        PairingOffer offer = f.Server.BeginPairing();
        string other = offer.Code == "000000" ? "000001" : "000000";
        string nonce = PairingProof.NewNonce();
        using var http = f.Http(pin: null);
        var start = await http.PostAsync(ApiPaths.PairStart, new PairStartRequest("Phone", Platforms.Ios, nonce), PfcJsonContext.Default.PairStartRequest);
        PairStartResponse sr = JsonSerializer.Deserialize(start.Body, PfcJsonContext.Default.PairStartResponse)!;

        Assert.True(PairingProof.Verify(offer.Code, nonce, sr.SpkiHash, sr.Proof));
        Assert.False(PairingProof.Verify(other, nonce, sr.SpkiHash, sr.Proof));
    }

    [Fact]
    public async Task A_wrong_code_is_refused_and_does_not_consume_the_offer()
    {
        await using var f = await ServerFixture.StartAsync();
        PairingOffer offer = f.Server.BeginPairing();
        string wrong = offer.Code == "123456" ? "654321" : "123456";
        using var http = f.Http();
        PairStartResponse sr = await StartAsync(http);

        var bad = await http.PostAsync(ApiPaths.PairComplete, new PairCompleteRequest(sr.PairingId, wrong), PfcJsonContext.Default.PairCompleteRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, bad.Status);
        Assert.Equal(ErrorCodes.Unauthorized, JsonSerializer.Deserialize(bad.Body, PfcJsonContext.Default.ErrorResponse)!.Error);

        var good = await http.PostAsync(ApiPaths.PairComplete, new PairCompleteRequest(sr.PairingId, offer.Code), PfcJsonContext.Default.PairCompleteRequest);
        Assert.Equal(HttpStatusCode.OK, good.Status);
    }

    [Fact]
    public async Task The_sixth_wrong_attempt_within_a_minute_is_rate_limited_and_pairing_is_blocked_for_a_minute()
    {
        await using var f = await ServerFixture.StartAsync();
        PairingOffer offer = f.Server.BeginPairing();
        string wrong = offer.Code == "111111" ? "222222" : "111111";
        using var http = f.Http();
        PairStartResponse sr = await StartAsync(http);

        for (int i = 1; i <= 5; i++)
        {
            var r = await http.PostAsync(ApiPaths.PairComplete, new PairCompleteRequest(sr.PairingId, wrong), PfcJsonContext.Default.PairCompleteRequest);
            Assert.Equal(HttpStatusCode.Unauthorized, r.Status);
        }

        // Even the correct code is refused while blocked.
        var sixth = await http.PostAsync(ApiPaths.PairComplete, new PairCompleteRequest(sr.PairingId, offer.Code), PfcJsonContext.Default.PairCompleteRequest);
        Assert.Equal((HttpStatusCode)429, sixth.Status);
        ErrorResponse err = JsonSerializer.Deserialize(sixth.Body, PfcJsonContext.Default.ErrorResponse)!;
        Assert.Equal(ErrorCodes.RateLimited, err.Error);
        Assert.InRange(err.RetryAfterSeconds!.Value, 1, 60);
        Assert.Equal(err.RetryAfterSeconds.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), sixth.Response.Headers.RetryAfter!.Delta!.Value.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));

        // Starting is blocked as well.
        var start = await http.PostAsync(ApiPaths.PairStart, NewStart(), PfcJsonContext.Default.PairStartRequest);
        Assert.Equal((HttpStatusCode)429, start.Status);

        // After the block the correct code works again (the offer is still valid at 61 s of its 120 s).
        f.Time.Advance(TimeSpan.FromSeconds(61));
        var after = await http.PostAsync(ApiPaths.PairComplete, new PairCompleteRequest(sr.PairingId, offer.Code), PfcJsonContext.Default.PairCompleteRequest);
        Assert.Equal(HttpStatusCode.OK, after.Status);
    }

    [Fact]
    public async Task Wrong_attempts_older_than_a_minute_do_not_count()
    {
        await using var f = await ServerFixture.StartAsync();
        PairingOffer offer = f.Server.BeginPairing();
        string wrong = offer.Code == "111111" ? "222222" : "111111";
        using var http = f.Http();
        PairStartResponse sr = await StartAsync(http);

        for (int round = 0; round < 2; round++)
        {
            for (int i = 0; i < 4; i++)
            {
                var r = await http.PostAsync(ApiPaths.PairComplete, new PairCompleteRequest(sr.PairingId, wrong), PfcJsonContext.Default.PairCompleteRequest);
                Assert.Equal(HttpStatusCode.Unauthorized, r.Status);
            }

            if (round == 0)
            {
                f.Time.Advance(TimeSpan.FromSeconds(61));
            }
        }

        // 8 wrong attempts in 2 minutes but never 5 inside one minute: not blocked (the offer is cancelled only at 10 wrong attempts in total).
        var ok = await http.PostAsync(ApiPaths.PairComplete, new PairCompleteRequest(sr.PairingId, offer.Code), PfcJsonContext.Default.PairCompleteRequest);
        Assert.Equal(HttpStatusCode.OK, ok.Status);
    }

    [Fact]
    public async Task An_expired_code_is_refused()
    {
        await using var f = await ServerFixture.StartAsync();
        PairingOffer offer = f.Server.BeginPairing();
        using var http = f.Http();
        PairStartResponse sr = await StartAsync(http);

        f.Time.Advance(TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1));

        var r = await http.PostAsync(ApiPaths.PairComplete, new PairCompleteRequest(sr.PairingId, offer.Code), PfcJsonContext.Default.PairCompleteRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, r.Status);
        Assert.False(f.Server.IsPairingOpen);
        Assert.Empty(await f.Server.ListDevicesAsync());
    }

    [Fact]
    public async Task A_code_works_once()
    {
        await using var f = await ServerFixture.StartAsync();
        PairingOffer offer = f.Server.BeginPairing();
        using var http = f.Http();
        PairStartResponse first = await StartAsync(http);
        PairStartResponse second = await StartAsync(http);

        var ok = await http.PostAsync(ApiPaths.PairComplete, new PairCompleteRequest(first.PairingId, offer.Code), PfcJsonContext.Default.PairCompleteRequest);
        Assert.Equal(HttpStatusCode.OK, ok.Status);

        var again = await http.PostAsync(ApiPaths.PairComplete, new PairCompleteRequest(second.PairingId, offer.Code), PfcJsonContext.Default.PairCompleteRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, again.Status);
        var start = await http.PostAsync(ApiPaths.PairStart, NewStart(), PfcJsonContext.Default.PairStartRequest);
        Assert.Equal(HttpStatusCode.NotFound, start.Status);
        Assert.Single(await f.Server.ListDevicesAsync());
    }

    [Fact]
    public async Task Only_a_few_proofs_are_handed_out_per_code()
    {
        await using var f = await ServerFixture.StartAsync();
        PairingOffer offer = f.Server.BeginPairing();
        using var http = f.Http();

        for (int i = 0; i < PairingManager.MaxProofsPerOffer; i++)
        {
            await StartAsync(http);
        }

        var r = await http.PostAsync(ApiPaths.PairStart, NewStart(), PfcJsonContext.Default.PairStartRequest);
        Assert.Equal(HttpStatusCode.NotFound, r.Status);
        Assert.False(f.Server.IsPairingOpen);
        Assert.NotEmpty(offer.Code);
    }

    [Fact]
    public async Task Pairing_is_closed_without_an_offer_and_after_cancel()
    {
        await using var f = await ServerFixture.StartAsync();
        using var http = f.Http();
        var closed = await http.PostAsync(ApiPaths.PairStart, NewStart(), PfcJsonContext.Default.PairStartRequest);
        Assert.Equal(HttpStatusCode.NotFound, closed.Status);

        f.Server.BeginPairing();
        f.Server.CancelPairing();
        var cancelled = await http.PostAsync(ApiPaths.PairStart, NewStart(), PfcJsonContext.Default.PairStartRequest);
        Assert.Equal(HttpStatusCode.NotFound, cancelled.Status);
    }

    [Fact]
    public async Task Malformed_requests_are_rejected()
    {
        await using var f = await ServerFixture.StartAsync();
        f.Server.BeginPairing();
        using var http = f.Http();

        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostRawAsync(ApiPaths.PairStart, "{not json")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync(ApiPaths.PairStart, new PairStartRequest("Phone", Platforms.Android, "AAAA"), PfcJsonContext.Default.PairStartRequest)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostRawAsync(ApiPaths.PairComplete, "null")).Status);
    }

    [Fact]
    public async Task The_operator_can_refuse_a_pairing()
    {
        await using var f = await ServerFixture.StartAsync(o => o.PairingApprover = (req, _) => ValueTask.FromResult(req.DeviceName != "Intruder"));
        PairingOffer offer = f.Server.BeginPairing();
        using var http = f.Http();
        var start = await http.PostAsync(ApiPaths.PairStart, new PairStartRequest("Intruder", Platforms.Other, PairingProof.NewNonce()), PfcJsonContext.Default.PairStartRequest);
        PairStartResponse sr = JsonSerializer.Deserialize(start.Body, PfcJsonContext.Default.PairStartResponse)!;

        var r = await http.PostAsync(ApiPaths.PairComplete, new PairCompleteRequest(sr.PairingId, offer.Code), PfcJsonContext.Default.PairCompleteRequest);

        Assert.Equal(HttpStatusCode.Forbidden, r.Status);
        Assert.Empty(await f.Server.ListDevicesAsync());
    }

    [Fact]
    public async Task A_fixed_simulator_code_stays_valid_and_can_be_used_repeatedly()
    {
        await using var f = await ServerFixture.StartAsync(o => o.FixedPairingCode = "424242");
        PairingOffer offer = f.Server.BeginPairing();
        Assert.Equal("424242", offer.Code);

        Paired a = await f.PairWithCodeAsync("424242", "First");
        f.Time.Advance(TimeSpan.FromHours(3));
        Paired b = await f.PairWithCodeAsync("424242", "Second");

        Assert.NotEqual(a.Token, b.Token);
        Assert.Equal(2, (await f.Server.ListDevicesAsync()).Count);
    }

    private static async Task<PairStartResponse> StartAsync(PinnedHttp http)
    {
        var start = await http.PostAsync(ApiPaths.PairStart, NewStart(), PfcJsonContext.Default.PairStartRequest);
        Assert.Equal(HttpStatusCode.OK, start.Status);
        return JsonSerializer.Deserialize(start.Body, PfcJsonContext.Default.PairStartResponse)!;
    }
}
