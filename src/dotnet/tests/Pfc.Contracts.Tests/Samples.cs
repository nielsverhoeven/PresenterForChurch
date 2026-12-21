// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using Pfc.Contracts;

namespace Pfc.Contracts.Tests;

/// <summary>Invented placeholder content for every message kind, keyed by golden file name.</summary>
internal static class Samples
{
    internal sealed record Sample(string File, object Value, Func<string> Serialize, Func<string, object?> Deserialize);

    private static readonly SlideInfo S0 = new(0, "V1", "First line of the slide\nSecond line of the slide");
    private static readonly SlideInfo S1 = new(1, "Chorus", "Placeholder chorus line");

    public static readonly ServiceOutline Outline = new("svc-1", "Sample service",
    [
        new ServiceItemInfo("item-1", ItemKinds.Text, "Welcome", 1),
        new ServiceItemInfo("item-2", ItemKinds.Song, "Sample song", 2),
        new ServiceItemInfo("item-3", ItemKinds.Reading, "Sample reading", 3),
    ]);

    public static readonly LiveState Live = new(
        "item-2", "Sample song", 0, "V1", S0.Text,
        new NextSlideInfo("item-2", 1, "Chorus", S1.Text),
        [S0, S1], Blank: false, Logo: false);

    public static readonly LiveState Idle = new(null, null, 0, null, null, null, [], Blank: true, Logo: false);

    private static Sample C(string file, ClientMessage m) =>
        new(file, m, () => PfcJson.Serialize(m), j => PfcJson.DeserializeClient(j));

    private static Sample S(string file, ServerMessage m) =>
        new(file, m, () => PfcJson.Serialize(m), j => PfcJson.DeserializeServer(j));

    public static readonly IReadOnlyList<Sample> All =
    [
        C("client.hello.json", new HelloMessage(1, "Sample phone")),
        C("client.hello-with-token.json", new HelloMessage(1, "Sample phone", "token-placeholder")),
        C("client.command.slide-next.json", Commands.Next("req-1", 41)),
        C("client.command.slide-prev.json", Commands.Prev("req-2", 41)),
        C("client.command.slide-goto.json", Commands.GotoSlide("req-3", "item-2", 1)),
        C("client.command.item-goto.json", Commands.GotoItem("req-4", "item-3")),
        C("client.command.output-blank.json", Commands.Blank("req-5", true)),
        C("client.command.output-logo.json", Commands.Logo("req-6", false)),
        C("client.command.output-clear.json", Commands.Clear("req-7", Layers.LowerThird)),
        C("client.command.snapshot-request.json", Commands.SnapshotRequest("req-8")),
        C("client.command.ping.json", Commands.Ping("req-9", 1766313600000)),

        S("server.welcome.json", new WelcomeMessage(1, "Sample server", Roles.Remote, "dev-1")),
        S("server.snapshot.json", new SnapshotMessage(41, Outline, Live)),
        S("server.event.json", new EventMessage(42, Live)),
        S("server.event-idle.json", new EventMessage(43, Idle)),
        S("server.service-changed.json", new ServiceChangedMessage(44, Outline)),
        S("server.result-ok.json", new ResultMessage("req-1", ResultStatus.Ok, 42)),
        S("server.result-conflict.json", new ResultMessage("req-2", ResultStatus.Conflict, 42, ErrorCodes.Conflict)),
        S("server.result-error.json", new ResultMessage("req-4", ResultStatus.Error, 42, ErrorCodes.NotFound)),
        S("server.pong.json", new PongMessage(1766313600000, 1766313600012, "req-9")),
        S("server.clients.json", new ClientsMessage([new ConnectedClient("Sample phone", Roles.Remote), new ConnectedClient("Sample tablet", Roles.StageViewer)])),
        S("server.bye-revoked.json", new ByeMessage(ByeReasons.Revoked)),
        S("server.bye-version.json", new ByeMessage(ByeReasons.Version)),

        D("pair.start-request.json", new PairStartRequest("Sample phone", Platforms.Android, "AAECAwQFBgcICQoLDA0ODw==", "q83vEjRWeJq83vEjRWeJq83vEjRWeJq83vEjRWeJq8w=")),
        D("pair.start-response.json", new PairStartResponse("pairing-1", "Sample server", "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=", "cHJvb2YtcGxhY2Vob2xkZXI=", "ICEiIyQlJicoKSorLC0uLw=="), PfcJsonContext.Default.PairStartResponse),
        D("pair.complete-request.json", new PairCompleteRequest("pairing-1", "123456", "EBESExQVFhcYGRobHB0eHw==")),
        D("pair.complete-response.json", new PairCompleteResponse("token-placeholder", "dev-1", Roles.Remote)),
        D("error.rate-limited.json", new ErrorResponse(ErrorCodes.RateLimited, "Too many attempts", 60)),

        D("rest.state-response.json", new StateResponse(41, Outline, Live)),
        D("rest.step-request.json", new StepRequest(41, "rest-1")),
        D("rest.goto-item-request.json", new GotoItemRequest("item-3", "rest-2")),
        D("rest.on-off-request.json", new OnOffRequest(true, "rest-3")),
        D("rest.clear-request.json", new ClearRequest(Layers.All, "rest-4")),
        D("rest.command-response.json", new CommandResponse(ResultStatus.Ok, 42)),
    ];

    private static Sample D<T>(string file, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T>? info = null)
        where T : notnull
    {
        info ??= (System.Text.Json.Serialization.Metadata.JsonTypeInfo<T>)PfcJsonContext.Default.GetTypeInfo(typeof(T))!;
        return new(file, value, () => JsonSerializer.Serialize(value, info), j => JsonSerializer.Deserialize(j, info));
    }
}
