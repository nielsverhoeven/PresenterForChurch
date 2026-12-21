// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Text.Json;
using Pfc.Contracts;
using Pfc.Show;

namespace Pfc.Server.Tests;

/// <summary>The REST subset for Bitfocus Companion (B09 AC6): Bearer token, same commands through the controller.</summary>
public sealed class RestTests
{
    private static CommandResponse Response(string body) => JsonSerializer.Deserialize(body, PfcJsonContext.Default.CommandResponse)!;

    [Fact]
    public async Task State_returns_seq_service_and_live_state_like_the_golden_sample()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        using var http = f.Http(p.Token);
        f.Show.Execute(new ItemGoto("item-2"), CommandOrigin.Operator);

        var (status, body) = await http.GetAsync(ApiPaths.State);

        Assert.Equal(HttpStatusCode.OK, status);
        StateResponse state = JsonSerializer.Deserialize(body, PfcJsonContext.Default.StateResponse)!;
        Assert.Equal(f.Show.State.Seq, state.Seq);
        Assert.Equal(3, state.Service.Items.Count);
        Assert.Equal("item-2", state.State.ItemId);
        Golden.AssertSameShape("rest.state-response.json", body);
    }

    [Fact]
    public async Task Next_previous_goto_blank_logo_and_clear_drive_the_show()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync("Companion", Roles.Operator);
        using var http = f.Http(p.Token);

        var next = await http.PostRawAsync(ApiPaths.Next, string.Empty);
        Assert.Equal(HttpStatusCode.OK, next.Status);
        Assert.Equal(new CommandResponse(ResultStatus.Ok, f.Show.State.Seq), Response(next.Body));
        Golden.AssertSameShape("rest.command-response.json", next.Body);
        Assert.Equal("item-1", f.Show.State.Live!.ItemId);
        Assert.Equal(new CommandOrigin(OriginKind.Api, p.DeviceId), f.Show.State.LastOrigin);

        Assert.Equal(HttpStatusCode.OK, (await http.PostRawAsync(ApiPaths.Next, "{}")).Status);
        Assert.Equal("item-2", f.Show.State.Live!.ItemId);
        Assert.Equal(HttpStatusCode.OK, (await http.PostRawAsync(ApiPaths.Previous, "{}")).Status);
        Assert.Equal("item-1", f.Show.State.Live!.ItemId);

        Assert.Equal(HttpStatusCode.OK, (await http.PostRawAsync(ApiPaths.GotoItem, "{\"itemId\":\"item-3\"}")).Status);
        Assert.Equal("item-3", f.Show.State.Live!.ItemId);

        Assert.Equal(HttpStatusCode.OK, (await http.PostRawAsync(ApiPaths.Blank, "{\"on\":true}")).Status);
        Assert.True(f.Show.State.Blank);
        Assert.Equal(HttpStatusCode.OK, (await http.PostRawAsync(ApiPaths.Blank, "{\"on\":false}")).Status);
        Assert.False(f.Show.State.Blank);
        Assert.Equal(HttpStatusCode.OK, (await http.PostRawAsync(ApiPaths.Logo, "{\"on\":true}")).Status);
        Assert.True(f.Show.State.Logo);
        Assert.Equal(HttpStatusCode.OK, (await http.PostRawAsync(ApiPaths.Clear, "{\"layer\":\"all\"}")).Status);
        Assert.Null(f.Show.State.Live);
        Assert.False(f.Show.State.Logo);
    }

    [Fact]
    public async Task Stale_expected_seq_is_409_and_unknown_items_are_404_and_bad_input_is_400()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired p = await f.PairAsync();
        using var http = f.Http(p.Token);
        long seq = f.Show.State.Seq;

        var conflict = await http.PostRawAsync(ApiPaths.Next, "{\"expectedSeq\":" + (seq - 1) + "}");
        Assert.Equal(HttpStatusCode.Conflict, conflict.Status);
        Assert.Equal(new CommandResponse(ResultStatus.Conflict, seq, ErrorCodes.Conflict), Response(conflict.Body));
        Assert.Equal(seq, f.Show.State.Seq);

        var ok = await http.PostRawAsync(ApiPaths.Next, "{\"expectedSeq\":" + seq + "}");
        Assert.Equal(HttpStatusCode.OK, ok.Status);

        var missing = await http.PostRawAsync(ApiPaths.GotoItem, "{\"itemId\":\"nope\"}");
        Assert.Equal(HttpStatusCode.NotFound, missing.Status);
        Assert.Equal(ErrorCodes.NotFound, JsonSerializer.Deserialize(missing.Body, PfcJsonContext.Default.ErrorResponse)!.Error);

        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostRawAsync(ApiPaths.Clear, "{\"layer\":\"nonsense\"}")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostRawAsync(ApiPaths.Blank, "not json")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostRawAsync(ApiPaths.GotoItem, "null")).Status);
    }

    [Fact]
    public async Task A_stage_viewer_may_read_but_not_command_and_a_revoked_token_stops_working()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired viewer = await f.PairAsync("Stage", Roles.StageViewer);
        using var http = f.Http(viewer.Token);

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(ApiPaths.State)).Status);
        var next = await http.PostRawAsync(ApiPaths.Next, string.Empty);
        Assert.Equal(HttpStatusCode.Forbidden, next.Status);
        Assert.Equal(ErrorCodes.Forbidden, JsonSerializer.Deserialize(next.Body, PfcJsonContext.Default.ErrorResponse)!.Error);
        Assert.Null(f.Show.State.Live);

        await f.Server.RevokeDeviceAsync(viewer.DeviceId);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(ApiPaths.State)).Status);
    }

    [Fact]
    public async Task A_rest_step_is_seen_by_websocket_clients_as_an_event()
    {
        await using var f = await ServerFixture.StartAsync();
        Paired remote = await f.PairAsync("Phone");
        Paired companion = await f.PairAsync("Companion", Roles.Operator);
        await using TestSocket s = await f.ConnectAsync(remote);
        using var http = f.Http(companion.Token);

        await http.PostRawAsync(ApiPaths.Next, string.Empty);

        EventMessage e = await s.WaitForAsync<EventMessage>();
        Assert.Equal("item-1", e.State.ItemId);
        Assert.Equal(f.Show.State.Seq, e.Seq);
    }

    [Fact]
    public async Task Only_https_is_offered()
    {
        await using var f = await ServerFixture.StartAsync();
        using var plain = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => plain.GetAsync($"http://127.0.0.1:{f.Server.Endpoint!.Port}{ApiPaths.State}"));
    }
}
