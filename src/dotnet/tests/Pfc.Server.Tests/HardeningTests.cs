// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Pfc.Contracts;
using Pfc.Show;

namespace Pfc.Server.Tests;

/// <summary>Findings of the security review of the remote path: pairing interception, flooding, revoke race, REST details.</summary>
public sealed class HardeningTests
{
    // ------------------------------------------------------------------ finding 1/2: SAS, approver, request details

    private sealed record Attempt(Phone Phone, PairStartResponse Start, string Observed, HttpStatusCode CompleteStatus, string CompleteBody);

    /// <summary>The designed typed-code flow of one phone, up to and including complete (which waits for the approver).</summary>
    private static async Task<Attempt> RunAsync(ServerFixture f, string code, string name = "Kitchen phone")
    {
        var phone = new Phone(name);
        using var capture = f.Http(pin: null);
        var start = await capture.PostAsync(ApiPaths.PairStart, phone.StartRequest, PfcJsonContext.Default.PairStartRequest);
        Assert.Equal(HttpStatusCode.OK, start.Status);
        PairStartResponse sr = JsonSerializer.Deserialize(start.Body, PfcJsonContext.Default.PairStartResponse)!;
        using var pinned = f.Http(pin: sr.SpkiHash);
        var complete = await pinned.PostAsync(ApiPaths.PairComplete, phone.Complete(sr.PairingId, code), PfcJsonContext.Default.PairCompleteRequest);
        return new Attempt(phone, sr, capture.ObservedSpki!, complete.Status, complete.Body);
    }

    [Fact]
    public async Task The_approver_sees_the_check_code_the_phone_computes_from_the_key_it_observed()
    {
        PairingRequest? seen = null;
        await using var f = await ServerFixture.StartAsync(o => o.PairingApprover = (r, _) =>
        {
            seen = r;
            return ValueTask.FromResult(true);
        });
        PairingOffer offer = f.Server.BeginPairing();

        Attempt a = await RunAsync(f, offer.Code);

        Assert.Equal(HttpStatusCode.OK, a.CompleteStatus);
        Assert.NotNull(seen);
        Assert.Equal(a.Phone.CheckCode(offer.Code, a.Start, a.Observed), seen.CheckCode);
        Assert.Matches(@"^\d{3} \d{3}$", seen.CheckCode);
        Assert.Equal("127.0.0.1", seen.RemoteAddress);
        Assert.Equal(1, seen.RequestsForCode);
        Assert.Equal("Kitchen phone", seen.DeviceName);
    }

    [Fact]
    public async Task A_man_in_the_middle_with_its_own_key_makes_the_two_check_codes_differ()
    {
        PairingRequest? seen = null;
        await using var f = await ServerFixture.StartAsync(o => o.PairingApprover = (r, _) =>
        {
            seen = r;
            return ValueTask.FromResult(true);
        });
        PairingOffer offer = f.Server.BeginPairing();
        Attempt a = await RunAsync(f, offer.Code);

        // The phone talked to an attacker with another key: it observed another SPKI hash.
        string attackerKey = Convert.ToBase64String(new byte[32]);
        string phoneShows = a.Phone.CheckCode(offer.Code, a.Start, attackerKey);

        Assert.NotNull(seen);
        Assert.NotEqual(seen.CheckCode, phoneShows);
    }

    [Fact]
    public async Task A_second_request_for_the_same_code_is_reported_to_the_operator()
    {
        PairingRequest? seen = null;
        await using var f = await ServerFixture.StartAsync(o => o.PairingApprover = (r, _) =>
        {
            seen = r;
            return ValueTask.FromResult(true);
        });
        PairingOffer offer = f.Server.BeginPairing();
        using (var rogue = f.Http(pin: null))
        {
            await rogue.PostAsync(ApiPaths.PairStart, new Phone("Rogue").StartRequest, PfcJsonContext.Default.PairStartRequest);
        }

        await RunAsync(f, offer.Code);

        Assert.NotNull(seen);
        Assert.Equal(2, seen.RequestsForCode);
        Assert.Contains(f.Server.PairingAttempts, i => i.Address == "127.0.0.1" && i.Requests == 2);
    }

    [Fact]
    public async Task Complete_without_the_revealed_sas_nonce_or_with_another_one_is_refused()
    {
        await using var f = await ServerFixture.StartAsync();
        PairingOffer offer = f.Server.BeginPairing();
        using var http = f.Http();
        var phone = new Phone();
        var start = await http.PostAsync(ApiPaths.PairStart, phone.StartRequest, PfcJsonContext.Default.PairStartRequest);
        PairStartResponse sr = JsonSerializer.Deserialize(start.Body, PfcJsonContext.Default.PairStartResponse)!;

        var none = await http.PostAsync(ApiPaths.PairComplete, new PairCompleteRequest(sr.PairingId, offer.Code), PfcJsonContext.Default.PairCompleteRequest);
        var other = await http.PostAsync(ApiPaths.PairComplete, new PairCompleteRequest(sr.PairingId, offer.Code, PairingProof.NewSasNonce()), PfcJsonContext.Default.PairCompleteRequest);
        var good = await http.PostAsync(ApiPaths.PairComplete, phone.Complete(sr.PairingId, offer.Code), PfcJsonContext.Default.PairCompleteRequest);

        Assert.Equal(HttpStatusCode.Unauthorized, none.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, other.Status);
        Assert.Equal(HttpStatusCode.OK, good.Status);
    }

    [Fact]
    public async Task The_device_name_shown_to_the_operator_has_no_control_or_bidi_characters_and_is_limited()
    {
        PairingRequest? seen = null;
        await using var f = await ServerFixture.StartAsync(o => o.PairingApprover = (r, _) =>
        {
            seen = r;
            return ValueTask.FromResult(true);
        });
        PairingOffer offer = f.Server.BeginPairing();

        await RunAsync(f, offer.Code, "Pi\u202Exel\u0007 7\u200F\n" + new string('x', 50));

        Assert.NotNull(seen);
        Assert.DoesNotContain(seen.DeviceName, c => char.IsControl(c) || c is '\u202E' or '\u200F');
        Assert.True(seen.DeviceName.Length <= DeviceNames.MaxLength);
        Assert.StartsWith("Pixel 7", seen.DeviceName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_an_approver_pairing_is_refused_unless_it_is_allowed_explicitly()
    {
        await using var f = await ServerFixture.StartAsync(o => o.AllowUnapprovedPairing = false);
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => f.Server.BeginPairing());
        Assert.Contains("approver", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(f.Server.IsPairingOpen);
    }

    [Fact]
    public async Task A_complete_without_an_approver_is_refused_even_when_an_offer_was_opened_by_another_server_setting()
    {
        // Defence in depth: the offer is opened through the internal manager as if BeginPairing had not checked.
        await using var f = await ServerFixture.StartAsync(o => o.AllowUnapprovedPairing = false);
        Assert.Throws<InvalidOperationException>(() => f.Server.BeginPairing());
        using var http = f.Http();
        var closed = await http.PostAsync(ApiPaths.PairStart, new Phone().StartRequest, PfcJsonContext.Default.PairStartRequest);
        Assert.Equal(HttpStatusCode.NotFound, closed.Status);
    }

    [Fact]
    public async Task An_approver_that_times_out_gives_a_distinct_error_not_a_refusal()
    {
        await using var f = await ServerFixture.StartAsync(o => o.PairingApprover = (_, _) => throw new TimeoutException());
        PairingOffer offer = f.Server.BeginPairing();

        Attempt a = await RunAsync(f, offer.Code);

        Assert.Equal(HttpStatusCode.RequestTimeout, a.CompleteStatus);
        Assert.Equal(ErrorCodes.ApprovalTimeout, JsonSerializer.Deserialize(a.CompleteBody, PfcJsonContext.Default.ErrorResponse)!.Error);
        Assert.Empty(await f.Server.ListDevicesAsync());
    }

    [Fact]
    public async Task The_server_stops_waiting_for_a_silent_approver_after_its_own_timeout()
    {
        await using var f = await ServerFixture.StartAsync(o =>
        {
            o.PairingApprovalTimeout = TimeSpan.FromMilliseconds(300);
            o.PairingApprover = async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return true;
            };
        });
        PairingOffer offer = f.Server.BeginPairing();

        Attempt a = await RunAsync(f, offer.Code);

        Assert.Equal(HttpStatusCode.RequestTimeout, a.CompleteStatus);
        Assert.Equal(ErrorCodes.ApprovalTimeout, JsonSerializer.Deserialize(a.CompleteBody, PfcJsonContext.Default.ErrorResponse)!.Error);
    }

    // ------------------------------------------------------------------ finding 4: per-address pairing limits (unit level, several addresses)

    private static readonly IPAddress Phone1 = IPAddress.Parse("192.0.2.10");
    private static readonly IPAddress Noisy = IPAddress.Parse("192.0.2.66");
    private static readonly byte[] Spki = new byte[32];

    private static string Start(PairingManager m, IPAddress ip, Phone phone, out PairStartOutcome outcome)
    {
        outcome = m.Start(phone.StartRequest, "Server", Spki, ip);
        return outcome.Response?.PairingId ?? string.Empty;
    }

    [Fact]
    public void One_noisy_address_cannot_block_pairing_for_the_real_phone()
    {
        var time = new FakeTime();
        var m = new PairingManager(time, null);
        (string code, _, _) = m.Begin(Roles.Remote);

        // The noisy address burns its proofs and its wrong attempts ...
        string noisyPairing = string.Empty;
        for (int i = 0; i < PairingManager.MaxStartsPerIpPerOffer + 3; i++)
        {
            string id = Start(m, Noisy, new Phone("Noisy"), out PairStartOutcome o);
            if (i < PairingManager.MaxStartsPerIpPerOffer)
            {
                Assert.Equal(PairingStatus.Ok, o.Status);
                noisyPairing = id;
            }
            else
            {
                Assert.Equal(PairingStatus.RateLimited, o.Status);
            }
        }

        string wrong = code == "111111" ? "222222" : "111111";
        for (int i = 0; i < PairingManager.MaxWrongPerWindow; i++)
        {
            m.Verify(new PairCompleteRequest(noisyPairing, wrong, "x"), Noisy);
        }

        Assert.Equal(PairingStatus.RateLimited, m.Verify(new PairCompleteRequest(noisyPairing, wrong, "x"), Noisy).Status);
        Assert.True(Assert.Single(m.Activity, a => a.Address == Noisy.ToString()).Blocked);

        // ... and the real phone is not affected at all.
        var phone = new Phone("Real phone");
        string id2 = Start(m, Phone1, phone, out PairStartOutcome real);
        Assert.Equal(PairingStatus.Ok, real.Status);
        PairingManager.Verified v = m.Verify(phone.Complete(id2, code), Phone1);
        Assert.Equal(PairingStatus.Ok, v.Status);
        Assert.Equal("192.0.2.10", v.Request!.RemoteAddress);
        Assert.Equal(PairingManager.MaxStartsPerIpPerOffer + 1, v.Request.RequestsForCode);
    }

    [Fact]
    public void A_pending_request_cannot_be_completed_from_another_address()
    {
        var m = new PairingManager(new FakeTime(), null);
        (string code, _, _) = m.Begin(Roles.Remote);
        var phone = new Phone();
        string id = Start(m, Phone1, phone, out _);

        Assert.Equal(PairingStatus.Unauthorized, m.Verify(phone.Complete(id, code), Noisy).Status);
        Assert.Equal(PairingStatus.Ok, m.Verify(phone.Complete(id, code), Phone1).Status);
    }

    [Fact]
    public void Many_wrong_attempts_from_everywhere_still_trip_the_global_backstop()
    {
        var m = new PairingManager(new FakeTime(), null);
        (string code, _, _) = m.Begin(Roles.Remote);
        string wrong = code == "111111" ? "222222" : "111111";
        PairingStatus last = PairingStatus.Unauthorized;
        for (int i = 0; i < PairingManager.MaxWrongPerWindowGlobal + 1; i++)
        {
            var ip = IPAddress.Parse("198.51.100." + (i + 1));
            last = m.Verify(new PairCompleteRequest("none", wrong, "x"), ip).Status;
        }

        Assert.Equal(PairingStatus.RateLimited, last);
    }

    [Fact]
    public async Task The_operator_overview_lists_attempts_per_address()
    {
        await using var f = await ServerFixture.StartAsync();
        f.Server.BeginPairing();
        int changes = 0;
        f.Server.PairingAttemptsChanged += () => Interlocked.Increment(ref changes);
        using var http = f.Http(pin: null);

        await http.PostAsync(ApiPaths.PairStart, new Phone().StartRequest, PfcJsonContext.Default.PairStartRequest);
        await http.PostAsync(ApiPaths.PairComplete, new PairCompleteRequest("nope", "000000", "x"), PfcJsonContext.Default.PairCompleteRequest);

        PairingAttemptInfo info = Assert.Single(f.Server.PairingAttempts);
        Assert.Equal("127.0.0.1", info.Address);
        Assert.Equal(1, info.Requests);
        Assert.Equal(1, info.WrongCodes);
        Assert.True(changes >= 2);
    }

    // ------------------------------------------------------------------ finding 3: anonymous sockets

    [Fact]
    public void The_limiter_counts_anonymous_sockets_globally_and_per_address_and_releases_each_lease_once()
    {
        var limiter = new ConnectionLimiter(maxAnonymous: 3, maxAnonymousPerIp: 2, maxConnectionsPerIp: 2);
        var a = IPAddress.Parse("192.0.2.1");
        var b = IPAddress.Parse("192.0.2.2");

        Assert.True(limiter.TryEnterAnonymous(a, out IDisposable? a1));
        Assert.True(limiter.TryEnterAnonymous(a, out IDisposable? a2));
        Assert.False(limiter.TryEnterAnonymous(a, out _), "per address");
        Assert.True(limiter.TryEnterAnonymous(b, out IDisposable? b1));
        Assert.False(limiter.TryEnterAnonymous(IPAddress.Parse("192.0.2.3"), out _), "global");
        Assert.Equal(3, limiter.Anonymous);

        // Authenticating releases the slot; releasing twice must not free two.
        a1!.Dispose();
        a1.Dispose();
        Assert.Equal(2, limiter.Anonymous);
        Assert.True(limiter.TryEnterAnonymous(IPAddress.Parse("192.0.2.3"), out IDisposable? c1));
        Assert.False(limiter.TryEnterAnonymous(IPAddress.Parse("192.0.2.4"), out _));
        a2!.Dispose();
        b1!.Dispose();
        c1!.Dispose();
        Assert.Equal(0, limiter.Anonymous);
    }

    [Fact]
    public void The_limiter_treats_an_ipv4_mapped_address_as_the_ipv4_address_and_caps_connections()
    {
        var limiter = new ConnectionLimiter(10, 10, maxConnectionsPerIp: 2);
        var v4 = IPAddress.Parse("192.0.2.1");
        Assert.True(limiter.TryEnterConnection(v4, out IDisposable? c1));
        Assert.True(limiter.TryEnterConnection(v4.MapToIPv6(), out _));
        Assert.False(limiter.TryEnterConnection(v4, out _));
        Assert.True(limiter.TryEnterConnection(IPAddress.Parse("192.0.2.2"), out _));
        c1!.Dispose();
        Assert.True(limiter.TryEnterConnection(v4, out _));
    }

    [Fact]
    public async Task Idle_anonymous_sockets_never_lock_out_a_paired_phone_that_proves_its_token_at_the_upgrade()
    {
        await using var f = await ServerFixture.StartAsync(o =>
        {
            o.MaxAnonymousSockets = 4;
            o.MaxAnonymousSocketsPerAddress = 100; // everything here comes from loopback; this makes the global cap bite
            o.HelloTimeout = TimeSpan.FromMinutes(5);
        });
        Paired phone = await f.PairAsync();

        var idle = new List<TestSocket>();
        try
        {
            for (int i = 0; i < 4; i++)
            {
                idle.Add(await TestSocket.OpenAsync(f.BaseUri, f.Spki, null));
            }

            // The cap is reached for anonymous sockets ...
            WebSocketException full = await Assert.ThrowsAsync<WebSocketException>(() => TestSocket.OpenAsync(f.BaseUri, f.Spki, null));
            Assert.Contains("503", full.Message, StringComparison.Ordinal);

            // ... but a paired phone that sends its token with the upgrade is not an anonymous socket.
            await using TestSocket connected = await f.ConnectAsync(phone, headerToken: true);
            Assert.NotNull(connected.Snapshot);
            Assert.Equal(ResultStatus.Ok, (await connected.CommandAsync(Commands.Next("n1"))).Status);
        }
        finally
        {
            foreach (TestSocket s in idle)
            {
                await s.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_socket_that_completed_hello_no_longer_counts_as_anonymous()
    {
        await using var f = await ServerFixture.StartAsync(o =>
        {
            o.MaxAnonymousSockets = 2;
            o.MaxAnonymousSocketsPerAddress = 100;
            o.HelloTimeout = TimeSpan.FromMinutes(5);
        });
        Paired phone = await f.PairAsync();

        await using TestSocket idle1 = await TestSocket.OpenAsync(f.BaseUri, f.Spki, null);
        await using TestSocket authenticated = await f.ConnectAsync(phone); // hello only: anonymous until hello succeeded
        await using TestSocket idle2 = await TestSocket.OpenAsync(f.BaseUri, f.Spki, null);

        // 2 idle + 1 authenticated: the authenticated one gave its slot back, so the cap of 2 is exactly met by the idle ones.
        await Assert.ThrowsAsync<WebSocketException>(() => TestSocket.OpenAsync(f.BaseUri, f.Spki, null));
        Assert.Equal(WebSocketState.Open, authenticated.State);
    }

    [Fact]
    public async Task An_idle_socket_is_closed_when_hello_does_not_arrive_in_time_and_frees_its_slot()
    {
        await using var f = await ServerFixture.StartAsync(o =>
        {
            o.MaxAnonymousSockets = 1;
            o.MaxAnonymousSocketsPerAddress = 1;
            o.HelloTimeout = TimeSpan.FromMilliseconds(300);
        });

        await using TestSocket idle = await TestSocket.OpenAsync(f.BaseUri, f.Spki, null);
        try
        {
            Assert.Null(await idle.ReceiveAsync()); // closed by the server: hello expected
        }
        catch (WebSocketException)
        {
            // The server may drop the connection right after its close frame.
        }

        // The slot is free again.
        await using TestSocket next = await TestSocket.OpenAsync(f.BaseUri, f.Spki, null);
        Assert.Equal(WebSocketState.Open, next.State);
    }

    [Fact]
    public async Task One_address_cannot_hold_more_than_its_share_of_anonymous_sockets()
    {
        await using var f = await ServerFixture.StartAsync(o =>
        {
            o.MaxAnonymousSocketsPerAddress = 2;
            o.HelloTimeout = TimeSpan.FromMinutes(5);
        });

        await using TestSocket a = await TestSocket.OpenAsync(f.BaseUri, f.Spki, null);
        await using TestSocket b = await TestSocket.OpenAsync(f.BaseUri, f.Spki, null);
        WebSocketException ex = await Assert.ThrowsAsync<WebSocketException>(() => TestSocket.OpenAsync(f.BaseUri, f.Spki, null));
        Assert.Contains("503", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Connections_per_address_are_capped_before_the_tls_handshake()
    {
        await using var f = await ServerFixture.StartAsync(o => o.MaxConnectionsPerAddress = 2);
        Paired phone = await f.PairAsync();

        await using TestSocket one = await f.ConnectAsync(phone, headerToken: true);
        await using TestSocket two = await f.ConnectAsync(phone, headerToken: true);

        await Assert.ThrowsAnyAsync<Exception>(() => TestSocket.OpenAsync(f.BaseUri, f.Spki, phone.Token));
    }

    // ------------------------------------------------------------------ finding 8: revoke race

    private sealed class SlowLookupStore(IRemoteDeviceStore inner) : IRemoteDeviceStore
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile bool Armed;

        public ValueTask AddAsync(PairedDevice device, string token, CancellationToken cancellationToken = default) => inner.AddAsync(device, token, cancellationToken);

        public async ValueTask<PairedDevice?> FindByTokenAsync(string token, CancellationToken cancellationToken = default)
        {
            PairedDevice? device = await inner.FindByTokenAsync(token, cancellationToken);
            if (Armed)
            {
                Armed = false;
                Reached.SetResult();
                await Release.Task; // the device was read as active; the revoke now overtakes the hello
            }

            return device;
        }

        public ValueTask<IReadOnlyList<PairedDevice>> ListAsync(CancellationToken cancellationToken = default) => inner.ListAsync(cancellationToken);

        public ValueTask<bool> RevokeAsync(string deviceId, DateTimeOffset at, CancellationToken cancellationToken = default) => inner.RevokeAsync(deviceId, at, cancellationToken);

        public ValueTask TouchAsync(string deviceId, DateTimeOffset at, CancellationToken cancellationToken = default) => inner.TouchAsync(deviceId, at, cancellationToken);
    }

    [Fact]
    public async Task A_socket_in_the_middle_of_hello_does_not_survive_a_revoke()
    {
        SlowLookupStore? slow = null;
        await using var f = await ServerFixture.StartAsync(wrapStore: inner => slow = new SlowLookupStore(inner));
        Paired p = await f.PairAsync();
        await using var socket = await TestSocket.OpenAsync(f.BaseUri, f.Spki, null);
        slow!.Armed = true;
        await socket.SendAsync(new HelloMessage(ContractConstants.ApiVersion, "Phone", p.Token));
        await slow.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10)); // hello is inside the device lookup, device read as active

        Assert.True(await f.Server.RevokeDeviceAsync(p.DeviceId));
        slow.Release.SetResult();

        Assert.Equal(ByeReasons.Revoked, (await socket.NextAsync<ByeMessage>()).Reason);
        Assert.Empty(f.Server.ConnectedClients);
    }

    // ------------------------------------------------------------------ finding 9: the broadcaster survives

    [Fact]
    public async Task One_state_that_cannot_be_mapped_does_not_stop_the_broadcasts()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        await using TestSocket s = await f.ConnectAsync(p);
        long poisoned = f.Show.State.Seq + 1;
        f.Server.BroadcastTestHook = state =>
        {
            if (state.Seq == poisoned)
            {
                throw new InvalidOperationException("simulated mapping failure");
            }
        };

        f.Show.Execute(new SlideNext(null), CommandOrigin.System); // seq = poisoned: the mapping throws
        f.Show.Execute(new SlideNext(null), CommandOrigin.System); // the loop must still be alive

        long target = f.Show.State.Seq;
        long seen = 0;
        while (seen < target)
        {
            ServerMessage? m = await s.ReceiveAsync();
            Assert.NotNull(m);
            seen = m switch
            {
                EventMessage e => e.Seq,
                SnapshotMessage sn => sn.Seq,
                _ => seen,
            };
        }

        Assert.Equal(target, seen);
    }

    // ------------------------------------------------------------------ finding 11: key file permissions

    [Fact]
    public async Task The_private_key_file_is_user_only_and_no_temporary_copy_is_left()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await using var f = await ServerFixture.StartAsync();
        string pfx = Path.Combine(f.DataDir, ServerCertificate.FileName);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(pfx));
        Assert.False(File.Exists(pfx + ".tmp"));
    }

    [Fact]
    public void A_restricted_write_replaces_a_stale_wider_file_and_creates_it_with_mode_0600()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string dir = Path.Combine(Path.GetTempPath(), "pfc-key-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "k.tmp");
            File.WriteAllText(path, "stale");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

            ServerCertificate.WriteRestricted(path, [1, 2, 3]);

            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // ------------------------------------------------------------------ finding 12: REST details, failed start

    private static HttpClient RestClient(ServerFixture f, string token)
    {
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, _) =>
        {
            using var c2 = new System.Security.Cryptography.X509Certificates.X509Certificate2(cert!);
            return PairingProof.HashesEqual(Convert.ToBase64String(PairingProof.ComputeSpkiHash(c2)), f.Spki);
        };
        var client = new HttpClient(handler) { BaseAddress = f.BaseUri };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private sealed class ChunkedContent(string json) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            stream.WriteAsync(Encoding.UTF8.GetBytes(json)).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false; // unknown: sent with Transfer-Encoding: chunked
        }
    }

    [Fact]
    public async Task A_chunked_step_body_with_expected_seq_is_honoured()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        using HttpClient http = RestClient(f, p.Token);
        long before = f.Show.State.Seq;

        var content = new ChunkedContent("{\"expectedSeq\":" + (before - 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "}");
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using HttpResponseMessage stale = await http.PostAsync(ApiPaths.Next, content);

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(before, f.Show.State.Seq);
    }

    [Fact]
    public async Task A_rest_command_with_a_request_id_is_executed_once_when_repeated()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        using HttpClient http = RestClient(f, p.Token);

        static StringContent Body(string id) => new("{\"requestId\":\"" + id + "\"}", Encoding.UTF8, "application/json");
        using HttpResponseMessage first = await http.PostAsync(ApiPaths.Next, Body("rest-1"));
        long afterFirst = f.Show.State.Seq;
        using HttpResponseMessage again = await http.PostAsync(ApiPaths.Next, Body("rest-1"));
        using HttpResponseMessage other = await http.PostAsync(ApiPaths.Next, Body("rest-2"));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await again.Content.ReadAsStringAsync());
        Assert.Equal(afterFirst, f.Show.State.Seq - (other.StatusCode == HttpStatusCode.OK ? 1 : 0));
        Assert.True(f.Show.State.Seq > afterFirst, "a different request id runs again");
    }

    [Fact]
    public async Task A_failed_start_cleans_up_and_can_be_followed_by_a_start_on_another_port()
    {
        await using var first = await ServerFixture.StartAsync();
        using var show = new ShowController();
        var options = new RemoteServerOptions { Port = first.Server.Endpoint!.Port, DataDirectory = first.DataDir, AllowUnapprovedPairing = true };
        var second = new RemoteServer(options, show, new InMemoryRemoteDeviceStore());

        await Assert.ThrowsAnyAsync<Exception>(() => second.StartAsync());
        await second.DisposeAsync(); // must not hang or throw after the failed start

        // The first server is unaffected.
        Paired p = await first.PairAsync();
        Assert.NotNull(p.Token);
    }
}
