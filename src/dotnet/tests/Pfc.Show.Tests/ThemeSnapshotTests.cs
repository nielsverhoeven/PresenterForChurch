// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Show;
using static Pfc.Show.Tests.Helpers;

namespace Pfc.Show.Tests;

/// <summary>Clear text keeps the background; editing or deleting a theme never changes what is live; section jumps follow the grid.</summary>
public class ThemeSnapshotTests
{
    private static readonly Theme Blue = Theme.Default with { Id = 4, Name = "Blue", BackgroundColor = "#001133" };

    private static CompiledService Themed() => Service(1,
        new CompiledServiceItem("T", ServiceItemKind.TextSlides, "Themed", 4, [new Slide("S1", "a"), new Slide("S2", "b")]),
        Item("P", 2));

    /// <summary>A mutable "theme store" like <c>ThemeStore</c>: the resolver reads its current content.</summary>
    private sealed class Store
    {
        public Dictionary<long, Theme> Themes { get; } = new() { [4] = Blue };

        public Theme Get(long? id) => id is { } i && Themes.TryGetValue(i, out Theme? t) ? t : Theme.Default;
    }

    [Fact]
    public void ClearTextKeepsTheBackgroundOfTheLastSlide()
    {
        var store = new Store();
        using var c = Loaded(Themed(), new ShowOptions(ThemeResolver: store.Get));
        c.Do(new SlideNext());
        Assert.Equal("#001133", SceneBuilder.Build(c.State, store.Get).Background.Color);

        c.Do(new OutputClear(ClearLayer.Slide));
        SceneModel cleared = SceneBuilder.Build(c.State, store.Get);
        Assert.Null(cleared.Slide);
        Assert.Equal("#001133", cleared.Background.Color);

        // Clear All is the full reset: back to the default background.
        c.Do(new OutputClear(ClearLayer.All));
        Assert.Equal("#000000", SceneBuilder.Build(c.State, store.Get).Background.Color);
    }

    [Fact]
    public void ClearTextKeepsTheBackgroundAlsoWithoutAThemeResolver()
    {
        using var c = Loaded(Themed());
        c.Do(new SlideNext());
        c.Do(new OutputClear(ClearLayer.Slide));
        Assert.Equal("#001133", SceneBuilder.Build(c.State, id => id == 4 ? Blue : Theme.Default).Background.Color);
    }

    [Fact]
    public void EditingOrDeletingTheThemeOfTheLiveItemDoesNotChangeWhatIsLive()
    {
        var store = new Store();
        using var c = Loaded(Themed(), new ShowOptions(ThemeResolver: store.Get));
        c.Do(new SlideNext());

        // Edit: another colour.
        store.Themes[4] = Blue with { BackgroundColor = "#AA0000" };
        Assert.Equal("#001133", SceneBuilder.Build(c.State, store.Get).Background.Color);

        // Delete: no fall back to the default theme while live; blank/logo/clear re-sends keep it.
        store.Themes.Remove(4);
        c.Do(new OutputBlank(true));
        c.Do(new OutputBlank(false));
        c.Do(new OutputLogo(true));
        Assert.Equal("#001133", SceneBuilder.Build(c.State, store.Get).Background.Color);
        c.Do(new OutputLogo(false));
        c.Do(new OutputClear(ClearLayer.Slide));
        Assert.Equal("#001133", SceneBuilder.Build(c.State, store.Get).Background.Color);

        // The next navigation picks up what the library has now (the theme is gone: default).
        c.Do(new SlideNext());
        Assert.Equal("#000000", SceneBuilder.Build(c.State, store.Get).Background.Color);
    }

    [Fact]
    public void ANewThemeVersionAppliesAtTheNextSlide()
    {
        var store = new Store();
        using var c = Loaded(Themed(), new ShowOptions(ThemeResolver: store.Get));
        c.Do(new SlideNext());
        store.Themes[4] = Blue with { BackgroundColor = "#00AA00" };
        c.Do(new SlideNext()); // second slide of the same item
        Assert.Equal("#00AA00", SceneBuilder.Build(c.State, store.Get).Background.Color);
    }

    [Fact]
    public void SectionJumpActsOnTheItemShownInTheGridNotTheLiveOne()
    {
        var song1 = new CompiledServiceItem("A", ServiceItemKind.Song, "A", null,
            [new Slide("V1", "a v1", null, null, SectionKind.Verse, 1), new Slide("R", "a r", null, null, SectionKind.Chorus, 0)]);
        var song2 = new CompiledServiceItem("B", ServiceItemKind.Song, "B", null,
            [new Slide("V1", "b v1", null, null, SectionKind.Verse, 1), new Slide("R", "b r", null, null, SectionKind.Chorus, 0)]);
        using var c = Loaded(Service(1, song1, song2));
        c.Do(new SlideNext()); // A:0 live
        Assert.Equal("A:0", c.Live());

        c.Do(new ItemSelect("B")); // the operator looks at B in the grid
        Assert.Equal(CommandStatus.Ok, c.Do(new SectionJump(SectionKind.Chorus)).Status);
        Assert.Equal("B:1", c.Live());
        Assert.Equal("B", c.State.SelectedItemId);
    }
}
