// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Engine.V1;

namespace Pfc.Engine.Client.Tests;

public class FramesAndPlanTests
{
    [Fact]
    public void Frame_round_trips_with_a_little_endian_length_prefix()
    {
        var ms = new MemoryStream();
        var msg = new ToEngine { Ping = new Ping { Nonce = 0x0102030405 } };
        Frames.Write(ms, msg);
        byte[] bytes = ms.ToArray();
        Assert.Equal(msg.CalculateSize(), bytes[0] | (bytes[1] << 8) | (bytes[2] << 16) | (bytes[3] << 24));
        ms.Position = 0;
        ToEngine? back = Frames.Read(ms, ToEngine.Parser);
        Assert.Equal(msg, back);
        Assert.Null(Frames.Read(ms, ToEngine.Parser)); // clean end
    }

    [Fact]
    public void Truncated_or_oversized_frames_are_protocol_errors()
    {
        Assert.Throws<InvalidDataException>(() => Frames.Read(new MemoryStream([5, 0, 0, 0, 1]), ToEngine.Parser));
        Assert.Throws<InvalidDataException>(() => Frames.Read(new MemoryStream([1, 0]), ToEngine.Parser));
        Assert.Throws<InvalidDataException>(() => Frames.Read(new MemoryStream([0, 0, 0, 0x7F]), ToEngine.Parser));
    }

    [Fact]
    public void Default_plan_has_the_outputs_of_the_design()
    {
        using var rings = RingDirectory.Create();
        OutputPlan plan = OutputPlan.CreateDefault(rings, new OutputPlanOptions { Audience = new OutputRoute(new ScreenTarget(), "PFC Audience") });
        Assert.Equal(
            [OutputPlan.Ids.AudienceScreen, OutputPlan.Ids.NdiAudience, OutputPlan.Ids.NdiStream, OutputPlan.Ids.NdiStage,
             OutputPlan.Ids.PreviewAudience, OutputPlan.Ids.PreviewStream, OutputPlan.Ids.PreviewStage],
            plan.Outputs.Select(o => o.Id));

        OutputDefinition audience = plan.Find(OutputPlan.Ids.NdiAudience)!;
        Assert.Equal(("PFC Audience", OutputProfile.Audience, 1920, 1080, new FrameRate(30)), (audience.Name, audience.Profile, audience.Width, audience.Height, audience.Fps));
        Assert.False(((NdiTarget)audience.Target).Alpha);

        OutputDefinition stream = plan.Find(OutputPlan.Ids.NdiStream)!;
        Assert.Equal(("PFC Stream", OutputProfile.Stream, new FrameRate(60)), (stream.Name, stream.Profile, stream.Fps));
        Assert.True(((NdiTarget)stream.Target).Alpha);

        OutputDefinition stage = plan.Find(OutputPlan.Ids.NdiStage)!;
        Assert.Equal(("PFC Stage", OutputProfile.Stage, new FrameRate(30)), (stage.Name, stage.Profile, stage.Fps));
        Assert.False(((NdiTarget)stage.Target).Alpha);

        Assert.All(plan.PreviewOutputs, p => Assert.Equal((480, 270), (p.Width, p.Height)));
        Assert.Equal(3, plan.PreviewOutputs.Count());
        Assert.Equal(3, plan.NdiOutputs.Count());
        Assert.All(plan.NdiOutputs, o => Assert.True(o.Width % 2 == 0));
        // Ring files live in the per-run folder and are unique.
        string[] paths = plan.Outputs.Select(o => o.Target switch { NdiTarget n => n.RingPath, PreviewTarget p => p.RingPath, _ => null }).Where(p => p is not null).Select(p => p!).ToArray();
        Assert.Equal(6, paths.Distinct().Count());
        Assert.All(paths, p => Assert.StartsWith(rings.Path, p, StringComparison.Ordinal));
    }

    /// <summary>Each of the three outputs goes to a screen, over NDI, both or neither.</summary>
    [Fact]
    public void Every_output_has_its_own_screen_and_ndi_source()
    {
        using var rings = RingDirectory.Create();
        OutputPlan plan = OutputPlan.CreateDefault(rings, new OutputPlanOptions
        {
            Audience = new OutputRoute(),
            Stream = new OutputRoute(new ScreenTarget(1), "Camera text"),
            Stage = new OutputRoute(new ScreenTarget(2)),
            Previews = false,
        });
        Assert.Equal([OutputPlan.Ids.StreamScreen, OutputPlan.Ids.StageScreen, OutputPlan.Ids.NdiStream], plan.Outputs.Select(o => o.Id));
        Assert.Equal([OutputProfile.Stream, OutputProfile.Stage, OutputProfile.Stream], plan.Outputs.Select(o => o.Profile));
        Assert.Equal(OutputProfile.Stage, OutputPlan.Ids.ProfileOfScreen(OutputPlan.Ids.StageScreen));
        Assert.Null(OutputPlan.Ids.ProfileOfScreen(OutputPlan.Ids.NdiStage));
    }

    [Fact]
    public void Outputs_map_to_the_protocol_messages()
    {
        using var rings = RingDirectory.Create();
        OutputPlan plan = OutputPlan.CreateDefault(rings, new OutputPlanOptions { Audience = new OutputRoute(new ScreenTarget(2)) });
        Output screen = plan.Find(OutputPlan.Ids.AudienceScreen)!.ToProto();
        Assert.Equal(Output.TargetOneofCase.Display, screen.TargetCase);
        Assert.Equal((2, true, false), (screen.Display.MonitorIndex, screen.Display.Fullscreen, screen.Display.WindowedDebug));

        Output stream = plan.Find(OutputPlan.Ids.NdiStream)!.ToProto();
        Assert.Equal(Profile.Stream, stream.Profile);
        Assert.Equal(Output.TargetOneofCase.NdiRing, stream.TargetCase);
        Assert.True(stream.NdiRing.Alpha);
        Assert.Equal((60u, 1u), (stream.Fps.Num, stream.Fps.Den));

        Output pv = plan.Find(OutputPlan.Ids.PreviewStage)!.ToProto();
        Assert.Equal(Profile.Stage, pv.Profile);
        Assert.Equal(Output.TargetOneofCase.PreviewRing, pv.TargetCase);
        Assert.EndsWith("preview-stage.ring", pv.PreviewRing.Path, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_output_ids_are_refused()
    {
        var o = new OutputDefinition("a", "A", OutputProfile.Audience, 640, 360, FrameRate.Fps30, new ScreenTarget());
        Assert.Throws<ArgumentException>(() => OutputPlan.Create([o, o]));
    }

    [Fact]
    public void Locator_finds_nothing_for_a_missing_explicit_path()
    {
        Assert.Null(BinaryLocator.FindEngine("/definitely/not/here/pfc-engine"));
        Assert.Null(BinaryLocator.FindGateway("/definitely/not/here/Pfc.NdiGateway"));
    }
}
