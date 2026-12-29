// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Net;
using Pfc.App;
using Pfc.Contracts;
using Pfc.Domain;
using Pfc.Engine.Client;
using Pfc.Server;
using Pfc.Show;

namespace Pfc.App.Tests;

/// <summary>
/// The whole application with the real engine: pair a client over HTTPS, drive it over WSS, look at the pictures in the
/// preview rings. Synchronisation is by conditions with timeouts, never by fixed sleeps.
/// </summary>
public class EndToEndTests
{
    [EngineFact]
    public async Task Remote_navigation_reaches_the_engine_and_survives_an_engine_crash()
    {
        await using AppFixture f = await AppFixture.StartAsync();
        PfcApplication app = f.App;
        Assert.NotNull(app.Server);
        Assert.NotNull(app.Outputs);
        await Wait.UntilAsync(() => app.Status.Engine.State == SupervisorState.Running, "engine running");

        // The idle picture: black audience, transparent stream.
        Shot idle = await Previews.UntilAsync(app, PreviewKind.Audience, s => s.Width > 0, "first audience frame");
        Assert.Equal(0, idle.NonBlack);
        Shot idleStream = await Previews.UntilAsync(app, PreviewKind.Stream, s => s.Width > 0, "first stream frame");
        Assert.True(idleStream.HasAlpha);
        Assert.Equal(0, idleStream.Visible);

        // Pair (typed-code flow, operator approval hook) and connect.
        (HttpStatusCode status, string token, string deviceId) = await f.PairAsync("Test phone");
        Assert.Equal(HttpStatusCode.OK, status);
        PairingRequest request = Assert.Single(f.PairingRequests);
        Assert.Equal("Test phone", request.DeviceName);
        await using TestSocket ws = await f.ConnectAsync(token);
        Assert.Equal(5, ws.Snapshot.Service.Items.Count);
        Assert.Null(ws.Snapshot.State.ItemId);
        await Wait.UntilAsync(() => app.Status.Remote.ConnectedClients == 1, "one connected client in the status");

        // slide.next: the welcome text goes live.
        (ResultMessage result, EventMessage? ev) = await ws.CommandAsync(Commands.Next(ws.NewRequestId()), e => e.State.ItemId is not null);
        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal("Welcome to the demo service", ev!.State.Text);

        Shot live = await Previews.UntilAsync(app, PreviewKind.Audience, s => s.NonBlack > 200, "text on the audience preview");
        Assert.NotEqual(idle.Hash, live.Hash);
        Assert.True(live.IsPremultiplied);

        Shot stream = await Previews.UntilAsync(app, PreviewKind.Stream, s => s.Visible > 200, "text on the stream preview");
        Assert.True(stream.HasAlpha);
        Assert.Equal(0, stream.At(0, 0).A);
        Assert.Equal(0, stream.At(stream.Width - 1, stream.Height - 1).A);
        Assert.True(stream.IsPremultiplied, "the stream preview must be premultiplied for the UI");

        // output.blank: the audience goes black.
        (ResultMessage blank, _) = await ws.CommandAsync(Commands.Blank(ws.NewRequestId(), true), e => e.State.Blank);
        Assert.Equal(ResultStatus.Ok, blank.Status);
        await Previews.UntilAsync(app, PreviewKind.Audience, s => s.NonBlack == 0, "black audience preview while blanked");

        // Back to the text, remember the picture, kill the engine.
        await ws.CommandAsync(Commands.Blank(ws.NewRequestId(), false), e => !e.State.Blank);
        Shot before = await Previews.UntilAsync(app, PreviewKind.Audience, s => s.NonBlack > 200, "text again after unblank");
        int? pid = app.Outputs!.Engine.EngineProcessId;
        Assert.NotNull(pid);
        using (Process engine = Process.GetProcessById(pid.Value))
        {
            engine.Kill();
        }

        await Wait.UntilAsync(() => app.Outputs.Engine.Restarts >= 1 && app.Outputs.Engine.State == SupervisorState.Running && app.Outputs.Engine.EngineProcessId is { } now && now != pid, "engine restarted");
        Shot after = await Previews.UntilAsync(app, PreviewKind.Audience, s => s.Hash == before.Hash, "the same picture after the restart");
        Assert.True(after.NonBlack > 200);

        // The song goes live: CCLI usage is logged.
        long songId = f.Seed.SongIds[0];
        ServiceItemInfo songItem = ws.Snapshot.Service.Items.First(i => i.Kind == ItemKinds.Song);
        (ResultMessage goSong, _) = await ws.CommandAsync(Commands.GotoItem(ws.NewRequestId(), songItem.Id), e => e.State.ItemId == songItem.Id);
        Assert.Equal(ResultStatus.Ok, goSong.Status);
        await Wait.UntilAsync(() => app.Library.Usage.GetAsync(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1)).GetAwaiter().GetResult().Any(u => u.SongId == songId), "a CCLI usage record for the song");
        _ = deviceId;
    }

    [EngineFact]
    public async Task Stage_message_and_lower_third_change_the_pictures()
    {
        await using AppFixture f = await AppFixture.StartAsync(with: o => o with { EnableRemote = false });
        PfcApplication app = f.App;
        Shot idle = await Previews.UntilAsync(app, PreviewKind.Audience, s => s.Width > 0, "first frame");
        Shot idleStage = await Previews.UntilAsync(app, PreviewKind.Stage, s => s.Width > 0, "first stage frame");
        app.Show.Execute(new LowerThirdShow("Placeholder Title", "Placeholder Subtitle"), CommandOrigin.Operator);
        await Previews.UntilAsync(app, PreviewKind.Audience, s => s.Hash != idle.Hash && s.NonBlack > 100, "lower third on the audience preview");
        app.Show.Execute(new StageMessage("Placeholder stage message"), CommandOrigin.Operator);
        await Previews.UntilAsync(app, PreviewKind.Stage, s => s.Hash != idleStage.Hash, "stage message on the stage preview");
    }

    [EngineFact]
    public async Task A_theme_change_waits_for_the_next_slide_and_never_changes_what_is_live()
    {
        await using AppFixture f = await AppFixture.StartAsync(with: o => o with { EnableRemote = false });
        PfcApplication app = f.App;
        app.Show.Execute(new SlideNext(), CommandOrigin.Operator);
        Shot dark = await Previews.UntilAsync(app, PreviewKind.Audience, s => s.NonBlack > 200, "text");
        Theme def = await app.Library.Themes.GetDefaultAsync();
        await app.Library.Themes.SaveAsync(def with { BackgroundColor = "#204080" });
        await app.ReloadThemesAsync();

        // What is live stays exactly as it is (a theme edit during a service must never change the screen under the operator's hands) ...
        await Task.Delay(1500);
        Shot still = await Previews.UntilAsync(app, PreviewKind.Audience, s => s.NonBlack > 200, "the live slide after the theme change");
        Assert.Equal(dark.Hash, still.Hash);

        // ... and the next slide that goes live uses the edited theme.
        app.Show.Execute(new SlideNext(), CommandOrigin.Operator);
        Shot blue = await Previews.UntilAsync(app, PreviewKind.Audience, s => s.Hash != dark.Hash && s.At(2, 2).B > 0x60, "blue background on the next slide");
        Assert.True(blue.At(2, 2).B > blue.At(2, 2).R);
    }

    [EngineFact]
    public async Task Pairing_is_refused_when_the_operator_denies()
    {
        await using AppFixture f = await AppFixture.StartAsync();
        f.Allow = false;
        (HttpStatusCode status, string token, _) = await f.PairAsync("Unknown phone");
        Assert.NotEqual(HttpStatusCode.OK, status);
        Assert.Equal(string.Empty, token);
        Assert.Single(f.PairingRequests);
        Assert.Empty(await f.App.Library.Devices.ListAsync());
    }

    [EngineFact]
    public async Task Output_settings_are_applied_while_running()
    {
        await using AppFixture f = await AppFixture.StartAsync(with: o => o with { EnableRemote = false });
        PfcApplication app = f.App;
        await Wait.UntilAsync(() => app.Status.Outputs.Count == 3, "three NDI outputs, no screen");
        await Wait.UntilAsync(() => app.Status.Outputs.All(o => o.State == AppOutputState.Ok), "all outputs green (dry-run gateways count one receiver)");
        await app.ApplyOutputSettingsAsync(app.OutputSettings with { Audience = app.OutputSettings.Audience with { NdiName = "Renamed Audience" } });
        await Wait.UntilAsync(() => app.Status.Outputs.Any(o => o.Name == "Renamed Audience" && o.State == AppOutputState.Ok), "renamed NDI source running");
        Assert.DoesNotContain(app.Status.Outputs, o => o.Name == "PfC Audience");
        await app.ApplyOutputSettingsAsync(app.OutputSettings with { Stage = app.OutputSettings.Stage with { NdiEnabled = false } });
        await Wait.UntilAsync(() => app.Status.Outputs.Count == 2 && app.Status.Outputs.All(o => o.State == AppOutputState.Ok), "stage no longer over NDI, the others still running");
        Assert.DoesNotContain(app.Status.Outputs, o => o.Profile == "Stage");
        await app.ApplyOutputSettingsAsync(app.OutputSettings with { DefaultTransition = "fade", LogoImagePath = null });
        app.Show.Execute(new SlideNext(), CommandOrigin.Operator);
        await Previews.UntilAsync(app, PreviewKind.Audience, s => s.NonBlack > 200, "text after the transition setting changed");
    }
}
