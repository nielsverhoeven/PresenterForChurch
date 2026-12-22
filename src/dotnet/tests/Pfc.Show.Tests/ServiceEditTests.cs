// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Show;
using static Pfc.Show.Tests.Helpers;

namespace Pfc.Show.Tests;

public class ServiceEditTests
{
    [Fact]
    public void LoadBuildsOutlineAndSelectsFirstItem()
    {
        using var c = Loaded();
        ServiceOutline o = c.State.Service!;
        Assert.Equal(["A", "B", "C"], o.Items.Select(i => i.ItemId));
        Assert.Equal(3, o.Items[2].SlideCount);
        Assert.Equal(["S1", "S2", "S3"], o.Items[2].SlideLabels);
        Assert.Equal("A", c.State.SelectedItemId);
    }

    [Fact]
    public void DuplicateItemIdsAreRejected()
    {
        using var c = new ShowController();
        Assert.Equal(CommandStatus.Invalid, c.Do(new ServiceLoad(Service(1, Item("A", 1), Item("A", 1)))).Status);
        Assert.Null(c.State.Service);
    }

    [Fact]
    public void UpdateNeverChangesTheLiveSlide()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("B", 1));
        SlideRef live = c.State.Live!;
        c.Do(new ServiceUpdate(Service(1, Item("X", 1), Item("C", 3), Item("B", 2) with { Title = "Renamed" })));
        Assert.Same(live, c.State.Live);
        Assert.Null(c.State.Next); // B is now the last item and live is its last slide
    }

    [Fact]
    public void UpdateRemovingTheLiveItemKeepsContentAndContinuesAfterIt()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("B", 1));
        SlideRef live = c.State.Live!;
        c.Do(new ServiceUpdate(Service(1, Item("A", 2), Item("C", 3))));
        Assert.Same(live, c.State.Live);
        Assert.Equal("B text 2", c.State.Live!.Text);
        Assert.Equal("C", c.State.Next!.ItemId);
        c.Do(new SlideNext());
        Assert.Equal("C:0", c.Live());
    }

    [Fact]
    public void PrevAfterRemovingTheLiveItemGoesToTheOneBeforeThatPosition()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("B", 0));
        c.Do(new ServiceUpdate(Service(1, Item("A", 2), Item("C", 3))));
        c.Do(new SlidePrev());
        Assert.Equal("A:1", c.Live());
    }

    [Fact]
    public void RemovingTheLastLiveItemMeansNextIsUnchanged()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("C", 2));
        c.Do(new ServiceUpdate(Service(1, Item("A", 2), Item("B", 2))));
        Assert.Equal("C:2", c.Live());
        Assert.Null(c.State.Next);
        Assert.Equal(CommandStatus.Unchanged, c.Do(new SlideNext()).Status);
        Assert.Equal("C:2", c.Live());
    }

    [Fact]
    public void ReorderingKeepsTheLivePositionOfTheItem()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("A", 1));
        c.Do(new ServiceUpdate(Service(1, Item("C", 3), Item("B", 2), Item("A", 2))));
        Assert.Equal("A:1", c.Live());
        Assert.Null(c.State.Next);
        c.Do(new SlidePrev());
        Assert.Equal("A:0", c.Live());
        c.Do(new SlidePrev());
        Assert.Equal("B:1", c.Live());
    }

    [Fact]
    public void InsertedItemIsPickedUpByNext()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("A", 1));
        c.Do(new ServiceUpdate(Service(1, Item("A", 2), Item("NEW", 1), Item("B", 2), Item("C", 3))));
        Assert.Equal("NEW", c.State.Next!.ItemId);
        c.Do(new SlideNext());
        Assert.Equal("NEW:0", c.Live());
    }

    [Fact]
    public void SelectionMovesWhenSelectedItemIsRemoved()
    {
        using var c = Loaded();
        c.Do(new ItemSelect("B"));
        c.Do(new ServiceUpdate(Service(1, Item("A", 2), Item("C", 3))));
        Assert.Equal("C", c.State.SelectedItemId);
        c.Do(new ServiceUpdate(Service(1)));
        Assert.Null(c.State.SelectedItemId);
        Assert.Null(c.State.Next);
    }

    [Fact]
    public void LoadingAnotherServiceKeepsTheLiveSlideOnScreen()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("B", 0));
        SlideRef live = c.State.Live!;
        c.Do(new OutputBlank(true));
        c.Do(new ServiceLoad(Service(2, Item("X", 1), Item("Y", 1))));
        Assert.Same(live, c.State.Live);
        Assert.True(c.State.Blank);
        Assert.Equal("X", c.State.Next!.ItemId);
        c.Do(new SlideNext());
        Assert.Equal("X:0", c.Live());
        Assert.Equal(CommandStatus.Unchanged, c.Do(new SlidePrev()).Status);
        Assert.Equal("X:0", c.Live());
    }

    [Fact]
    public void ChoosingAnotherServiceAndComingBackCarriesOnWhereItWas()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("B", 0));
        SlideRef live = c.State.Live!;

        // Another service is only looked at: nothing goes live there.
        c.Do(new ServiceLoad(Service(2, Item("X", 2), Item("Y", 1))));
        Assert.Same(live, c.State.Live);
        Assert.Equal("X", c.State.SelectedItemId);
        Assert.Equal("X:0", $"{c.State.Next!.ItemId}:{c.State.Next.Index}");

        c.Do(new ServiceLoad(Abc()));
        Assert.Same(live, c.State.Live);
        Assert.Equal("B", c.State.SelectedItemId);
        Assert.Equal("B:1", $"{c.State.Next!.ItemId}:{c.State.Next.Index}");
        c.Do(new SlideNext());
        Assert.Equal("B:1", c.Live());
        c.Do(new SlidePrev());
        Assert.Equal("B:0", c.Live());
    }

    [Fact]
    public void AServiceThatWasLeftStartsAtItsFirstItemOnceTheOtherOneWentLive()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("B", 0));
        c.Do(new ServiceLoad(Service(2, Item("X", 2), Item("Y", 1))));
        c.Do(new SlideNext());
        Assert.Equal("X:0", c.Live());

        // What is live belongs to the other service now: this one starts at the top, and the other one is remembered.
        c.Do(new ServiceLoad(Abc()));
        Assert.Equal("X:0", c.Live());
        Assert.Equal("A", c.State.SelectedItemId);
        Assert.Equal("A:0", $"{c.State.Next!.ItemId}:{c.State.Next.Index}");
        c.Do(new ServiceLoad(Service(2, Item("X", 2), Item("Y", 1))));
        Assert.Equal("X:1", $"{c.State.Next!.ItemId}:{c.State.Next.Index}");
    }

    [Fact]
    public void ComingBackToAServiceWhoseItemIsGoneCarriesOnAtTheItemThatCameAfterIt()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("B", 1));
        c.Do(new ServiceLoad(Service(2, Item("X", 2))));
        c.Do(new ServiceLoad(Service(1, Item("A", 2), Item("C", 3))));
        Assert.Equal("B:1", c.Live());
        Assert.Equal("C", c.State.SelectedItemId);
        Assert.Equal("C:0", $"{c.State.Next!.ItemId}:{c.State.Next.Index}");
        c.Do(new SlideNext());
        Assert.Equal("C:0", c.Live());
    }

    [Fact]
    public void ComingBackSkipsEveryFollowerThatIsGoneToo()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("A", 1));
        c.Do(new ServiceLoad(Service(2, Item("X", 2))));
        c.Do(new ServiceLoad(Service(1, Item("N", 1), Item("C", 3))));
        Assert.Equal("C:0", $"{c.State.Next!.ItemId}:{c.State.Next.Index}");
    }

    [Fact]
    public void ComingBackAfterTheLastItemWasRemovedDoesNotStartAgainAtTheTop()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("C", 0));
        c.Do(new ServiceLoad(Service(2, Item("X", 2))));
        c.Do(new ServiceLoad(Service(1, Item("A", 2), Item("B", 2))));
        Assert.Null(c.State.Next);
        Assert.Equal("B", c.State.SelectedItemId);
    }

    [Fact]
    public void ComingBackWhenTheItemAndEverythingAfterItAreGoneIsAtTheEnd()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("B", 0));
        c.Do(new ServiceLoad(Service(2, Item("X", 2))));
        c.Do(new ServiceLoad(Service(1, Item("A", 2))));
        Assert.Null(c.State.Next);
        Assert.Equal("A", c.State.SelectedItemId);
    }

    [Fact]
    public void ComingBackToAServiceThatSharesNothingStartsAtItsFirstItem()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("A", 0));
        c.Do(new ServiceLoad(Service(2, Item("X", 2))));
        c.Do(new ServiceLoad(Service(1, Item("P", 2), Item("Q", 2))));
        Assert.Equal("P:0", $"{c.State.Next!.ItemId}:{c.State.Next.Index}");
    }

    [Fact]
    public void ADeletedServiceThatComesBackCarriesOnWhereItWas()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("C", 1));
        // The open service is deleted (another one is opened in its place) and brought back with Undo, under its own id.
        c.Do(new ServiceLoad(Service(7, Item("N", 1))));
        c.Do(new ServiceLoad(Abc()));
        Assert.Equal("C:1", c.Live());
        Assert.Equal("C:2", $"{c.State.Next!.ItemId}:{c.State.Next.Index}");
    }

    [Fact]
    public void PuttingTheRemovedLiveItemBackCarriesOnInsideItAndDoesNotReplayIt()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("B", 0));
        SlideRef live = c.State.Live!;
        c.Do(new ServiceUpdate(Service(1, Item("A", 2), Item("C", 3))));
        Assert.Equal("C:0", $"{c.State.Next!.ItemId}:{c.State.Next.Index}");

        // Undo puts B back where it was.
        c.Do(new ServiceUpdate(Abc()));
        Assert.Same(live, c.State.Live);
        Assert.Equal("B:1", $"{c.State.Next!.ItemId}:{c.State.Next.Index}");
        c.Do(new SlideNext());
        Assert.Equal("B:1", c.Live());
    }

    [Fact]
    public void ARemovedItemThatComesBackAfterAnotherSlideWentLiveDoesNotTakeThePlaceBack()
    {
        using var c = Loaded();
        c.Do(new SlideGoto("B", 0));
        c.Do(new ServiceUpdate(Service(1, Item("A", 2), Item("C", 3))));
        c.Do(new SlideNext());
        Assert.Equal("C:0", c.Live());
        c.Do(new ServiceUpdate(Abc()));
        Assert.Equal("C:1", $"{c.State.Next!.ItemId}:{c.State.Next.Index}");
    }
}
