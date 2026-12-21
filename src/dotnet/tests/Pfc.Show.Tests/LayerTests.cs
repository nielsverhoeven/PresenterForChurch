// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Show;
using static Pfc.Show.Tests.Helpers;

namespace Pfc.Show.Tests;

public class LayerTests
{
    [Fact]
    public void BlankAndLogoAreExplicitStatesNotToggles()
    {
        using var c = Loaded();
        Assert.Equal(CommandStatus.Ok, c.Do(new OutputBlank(true)).Status);
        Assert.Equal(CommandStatus.Unchanged, c.Do(new OutputBlank(true)).Status);
        Assert.True(c.State.Blank);
        Assert.Equal(CommandStatus.Ok, c.Do(new OutputBlank(false)).Status);
        Assert.Equal(CommandStatus.Unchanged, c.Do(new OutputBlank(false)).Status);
        Assert.False(c.State.Blank);
        c.Do(new OutputLogo(true));
        Assert.True(c.State.Logo);
        c.Do(new OutputLogo(false));
        Assert.False(c.State.Logo);
    }

    [Fact]
    public void LowerThirdMessageAnnouncementAndStageMessage()
    {
        using var c = Loaded();
        c.Do(new LowerThirdShow("  Jane Doe ", "Reader"));
        Assert.Equal(new LowerThirdContent("Jane Doe", "Reader"), c.State.LowerThird);
        c.Do(new MessageShow("Please be seated"));
        Assert.Equal("Please be seated", c.State.Message);
        c.Do(new AnnouncementShow("/img/a.png"));
        Assert.Equal("/img/a.png", c.State.Announcement!.ImagePath);
        c.Do(new StageMessage("Wrap up"));
        Assert.Equal("Wrap up", c.State.StageMessage);
        c.Do(new StageMessage("  "));
        Assert.Null(c.State.StageMessage);
        Assert.Equal(CommandStatus.Invalid, c.Do(new LowerThirdShow(" ")).Status);
        Assert.Equal(CommandStatus.Invalid, c.Do(new MessageShow("")).Status);
        Assert.Equal(CommandStatus.Invalid, c.Do(new AnnouncementShow(null, null)).Status);
    }

    [Fact]
    public void ClearPerLayer()
    {
        using var c = Loaded();
        c.Do(new SlideNext());
        c.Do(new LowerThirdShow("A"));
        c.Do(new MessageShow("M"));
        c.Do(new AnnouncementShow(null, "T"));
        c.Do(new OutputClear(ClearLayer.LowerThird));
        Assert.Null(c.State.LowerThird);
        Assert.NotNull(c.State.Message);
        c.Do(new OutputClear(ClearLayer.Message));
        Assert.Null(c.State.Message);
        c.Do(new OutputClear(ClearLayer.Announcement));
        Assert.Null(c.State.Announcement);
        Assert.NotNull(c.State.Live);
        Assert.Equal(CommandStatus.Unchanged, c.Do(new OutputClear(ClearLayer.Message)).Status);
    }

    [Fact]
    public void ClearAllKeepsBlankAndStageMessage()
    {
        using var c = Loaded();
        c.Do(new SlideNext());
        c.Do(new LowerThirdShow("A"));
        c.Do(new MessageShow("M"));
        c.Do(new OutputLogo(true));
        c.Do(new OutputBlank(true));
        c.Do(new StageMessage("S"));
        c.Do(new OutputClear(ClearLayer.All));
        ShowState s = c.State;
        Assert.Null(s.Live);
        Assert.Null(s.LowerThird);
        Assert.Null(s.Message);
        Assert.False(s.Logo);
        Assert.True(s.Blank);
        Assert.Equal("S", s.StageMessage);
    }

    [Fact]
    public void PreviewAndTake()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("A", 0));
        Assert.Equal(CommandStatus.Invalid, c.Do(new Take()).Status);
        Assert.Equal(CommandStatus.Ok, c.Do(new PreviewSelect("B", 1)).Status);
        Assert.Equal("A:0", c.Live());
        Assert.Equal("B", c.State.Preview!.ItemId);
        Assert.Equal(1, c.State.Preview.Index);
        c.Do(new OutputBlank(true));
        Assert.Equal(CommandStatus.Ok, c.Do(new Take()).Status);
        Assert.Equal("B:1", c.Live());
        Assert.Null(c.State.Preview);
        Assert.False(c.State.Blank);
        Assert.Equal("C", c.State.Next!.ItemId);
        Assert.Equal(CommandStatus.NotFound, c.Do(new PreviewSelect("B", 5)).Status);
    }

    [Fact]
    public void ServiceEditDoesNotAffectPreviewContent()
    {
        using var c = Loaded();
        c.Do(new PreviewSelect("B", 0));
        c.Do(new ServiceUpdate(Service(1, Item("A", 2), Item("C", 3))));
        Assert.Equal("B", c.State.Preview!.ItemId);
        Assert.Equal(CommandStatus.Ok, c.Do(new Take()).Status);
        Assert.Equal("B:0", c.Live());
    }
}
