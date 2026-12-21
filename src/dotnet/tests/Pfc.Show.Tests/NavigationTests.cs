// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Show;
using static Pfc.Show.Tests.Helpers;

namespace Pfc.Show.Tests;

public class NavigationTests
{
    [Fact]
    public void InitialStateHasNothingLiveAndNextIsFirstSlide()
    {
        using var c = Loaded();
        Assert.Null(c.State.Live);
        Assert.Equal("A", c.State.SelectedItemId);
        Assert.Equal("A", c.State.Next!.ItemId);
        Assert.Equal(0, c.State.Next.Index);
    }

    [Fact]
    public void NextStartsAtSelectedItem()
    {
        using var c = Loaded();
        c.Do(new ItemSelect("B"));
        Assert.Equal("-", c.Live());
        c.Do(new SlideNext());
        Assert.Equal("B:0", c.Live());
    }

    [Fact]
    public void NextPagesThroughItemsAndClampsAtTheEnd()
    {
        using var c = Loaded();
        var seen = new List<string>();
        for (int i = 0; i < 7; i++)
        {
            c.Do(new SlideNext());
            seen.Add(c.Live());
        }

        Assert.Equal(["A:0", "A:1", "B:0", "B:1", "C:0", "C:1", "C:2"], seen);
        long seq = c.State.Seq;
        CommandResult r = c.Do(new SlideNext());
        Assert.Equal(CommandStatus.Unchanged, r.Status);
        Assert.Equal(seq, c.State.Seq);
        Assert.Null(c.State.Next);
    }

    [Fact]
    public void PrevGoesToLastSlideOfPreviousItemAndClampsAtStart()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("C", 0));
        c.Do(new SlidePrev());
        Assert.Equal("B:1", c.Live());
        c.Do(new SlidePrev());
        c.Do(new SlidePrev());
        c.Do(new SlidePrev());
        Assert.Equal("A:0", c.Live());
        Assert.Equal(CommandStatus.Unchanged, c.Do(new SlidePrev()).Status);
        Assert.Equal("A:0", c.Live());
    }

    [Fact]
    public void PrevWithNothingLiveDoesNothing() => Assert.Equal(CommandStatus.Unchanged, Loaded().Do(new SlidePrev()).Status);

    [Fact]
    public void StopAtEndOfItemSetting()
    {
        using var c = Loaded(options: new ShowOptions(StopAtEndOfItem: true));
        c.Do(new SlideNext());
        c.Do(new SlideNext());
        Assert.Equal("A:1", c.Live());
        Assert.Equal(CommandStatus.Unchanged, c.Do(new SlideNext()).Status);
        Assert.Null(c.State.Next);
        c.Do(new ItemGoto("B"));
        Assert.Equal(CommandStatus.Unchanged, c.Do(new SlidePrev()).Status);
        Assert.Equal("B:0", c.Live());
    }

    [Fact]
    public void OptionsCanBeChangedThroughACommand()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("A", 1));
        Assert.Equal("B", c.State.Next!.ItemId);
        Assert.Equal(CommandStatus.Ok, c.Do(new OptionsSet(true)).Status);
        Assert.Null(c.State.Next);
        Assert.True(c.State.StopAtEndOfItem);
        Assert.Equal(CommandStatus.Unchanged, c.Do(new OptionsSet(true)).Status);
    }

    [Fact]
    public void ItemsWithoutSlidesAreSkipped()
    {
        using var c = Loaded(Service(1, Item("A", 1), Item("E", 0), Item("C", 1)));
        c.Do(new SlideNext());
        c.Do(new SlideNext());
        Assert.Equal("C:0", c.Live());
        c.Do(new SlidePrev());
        Assert.Equal("A:0", c.Live());
        Assert.Equal(CommandStatus.Invalid, c.Do(new ItemGoto("E")).Status);
    }

    [Fact]
    public void SlideGotoSetsLiveAndSelection()
    {
        using var c = Loaded();
        Assert.Equal(CommandStatus.Ok, c.Do(new SlideGoto("B", 1)).Status);
        Assert.Equal("B:1", c.Live());
        Assert.Equal("B", c.State.SelectedItemId);
        Assert.Equal("C", c.State.Next!.ItemId);
        Assert.Equal(CommandStatus.NotFound, c.Do(new SlideGoto("B", 2)).Status);
        Assert.Equal(CommandStatus.NotFound, c.Do(new SlideGoto("B", -1)).Status);
        Assert.Equal(CommandStatus.NotFound, c.Do(new SlideGoto("Z", 0)).Status);
        Assert.Equal("B:1", c.Live());
    }

    [Fact]
    public void ItemGotoPutsFirstSlideLive()
    {
        using var c = Loaded();
        c.Do(new ItemGoto("C"));
        Assert.Equal("C:0", c.Live());
        Assert.Equal(CommandStatus.NotFound, c.Do(new ItemGoto("nope")).Status);
    }

    [Fact]
    public void ItemSelectDoesNotChangeWhatIsLive()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("A", 1));
        SlideRef? before = c.State.Live;
        Assert.Equal(CommandStatus.Ok, c.Do(new ItemSelect("C")).Status);
        Assert.Equal("C", c.State.SelectedItemId);
        Assert.Same(before, c.State.Live);
        Assert.Equal("B", c.State.Next!.ItemId); // next still follows the live position
        Assert.Equal(CommandStatus.Unchanged, c.Do(new ItemSelect("C")).Status);
        Assert.Equal(CommandStatus.NotFound, c.Do(new ItemSelect("zzz")).Status);
    }

    [Fact]
    public void ExpectedSeqConflictChangesNothing()
    {
        using var c = Loaded();
        c.Do(new SlideNext());
        long seq = c.State.Seq;
        CommandResult stale = c.Do(new SlideNext(ExpectedSeq: seq - 1));
        Assert.Equal(CommandStatus.Conflict, stale.Status);
        Assert.Equal(seq, c.State.Seq);
        Assert.Equal("A:0", c.Live());
        CommandResult ok = c.Do(new SlideNext(ExpectedSeq: seq));
        Assert.Equal(CommandStatus.Ok, ok.Status);
        Assert.Equal("A:1", c.Live());
        Assert.Equal(CommandStatus.Conflict, c.Do(new SlidePrev(ExpectedSeq: seq)).Status);
        Assert.Equal("A:1", c.Live());
    }

    [Fact]
    public void SeqIncreasesByOnePerChange()
    {
        using var c = Loaded();
        long s0 = c.State.Seq;
        c.Do(new SlideNext());
        c.Do(new OutputBlank(true));
        c.Do(new OutputBlank(true)); // no change
        Assert.Equal(s0 + 2, c.State.Seq);
    }

    [Fact]
    public void NavigationClearsBlankAndLogo()
    {
        using var c = Loaded();
        c.Do(new SlideNext());
        c.Do(new OutputBlank(true));
        c.Do(new OutputLogo(true));
        c.Do(new SlideNext());
        Assert.False(c.State.Blank);
        Assert.False(c.State.Logo);
        Assert.Equal("A:1", c.Live());
        c.Do(new OutputBlank(true));
        c.Do(new SlideGoto("B", 0));
        Assert.False(c.State.Blank);
    }

    [Fact]
    public void NextAtEndOfServiceWhileBlankedDoesNotUnblank()
    {
        using var c = Loaded(Service(1, Item("A", 1)));
        c.Do(new SlideNext());
        c.Do(new OutputBlank(true));
        c.Do(new SlideNext());
        Assert.True(c.State.Blank);
    }

    [Fact]
    public void ClearSlideKeepsPositionSoNextContinues()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("A", 1));
        Assert.Equal(CommandStatus.Ok, c.Do(new OutputClear(ClearLayer.Slide)).Status);
        Assert.Null(c.State.Live);
        Assert.Equal(CommandStatus.Unchanged, c.Do(new OutputClear(ClearLayer.Slide)).Status);
        c.Do(new SlideNext());
        Assert.Equal("B:0", c.Live());
    }

    [Fact]
    public void SectionJumpFindsKindAndNumber()
    {
        var slides = new[]
        {
            new Slide("V1", "a", null, null, SectionKind.Verse, 1),
            new Slide("R", "b", null, null, SectionKind.Chorus, 1),
            new Slide("V2", "c", null, null, SectionKind.Verse, 2),
            new Slide("V2b", "d", null, null, SectionKind.Verse, 2),
            new Slide("B", "e", null, null, SectionKind.Bridge, 1),
        };
        var svc = Service(1, new CompiledServiceItem("S", ServiceItemKind.Song, "Song", null, slides, 1), Item("T", 1));
        using var c = Loaded(svc);
        c.Do(new ItemGoto("S"));
        Assert.Equal(CommandStatus.Ok, c.Do(new SectionJump(SectionKind.Verse, 2)).Status);
        Assert.Equal("S:2", c.Live());
        c.Do(new SectionJump(SectionKind.Chorus));
        Assert.Equal("S:1", c.Live());
        c.Do(new SectionJump(SectionKind.Bridge));
        Assert.Equal("S:4", c.Live());
        Assert.Equal(CommandStatus.NotFound, c.Do(new SectionJump(SectionKind.Verse, 9)).Status);
        Assert.Equal(CommandStatus.NotFound, c.Do(new SectionJump(SectionKind.Ending)).Status);
        Assert.Equal("S:4", c.Live());
    }

    [Fact]
    public void SectionJumpUsesSelectedItemWhenNothingLive()
    {
        var slides = new[] { new Slide("V1", "a", null, null, SectionKind.Verse, 1), new Slide("R", "b", null, null, SectionKind.Chorus, 1) };
        using var c = Loaded(Service(1, Item("T", 1), new CompiledServiceItem("S", ServiceItemKind.Song, "Song", null, slides)));
        c.Do(new ItemSelect("S"));
        c.Do(new SectionJump(SectionKind.Chorus));
        Assert.Equal("S:1", c.Live());
    }

    [Fact]
    public void CommandsWithoutServiceAreHarmless()
    {
        using var c = new ShowController();
        Assert.Equal(CommandStatus.Unchanged, c.Do(new SlideNext()).Status);
        Assert.Equal(CommandStatus.Unchanged, c.Do(new SlidePrev()).Status);
        Assert.Equal(CommandStatus.NotFound, c.Do(new ItemGoto("x")).Status);
        Assert.Equal(CommandStatus.NotFound, c.Do(new SectionJump(SectionKind.Verse, 1)).Status);
    }

    [Fact]
    public void LastOriginIsRecorded()
    {
        using var c = Loaded();
        c.Execute(new SlideNext(), CommandOrigin.Remote("dev-1"));
        Assert.Equal(CommandOrigin.Remote("dev-1"), c.State.LastOrigin);
    }
}
