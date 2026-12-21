// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Show;
using static Pfc.Show.Tests.Helpers;

namespace Pfc.Show.Tests;

public class ScenarioTests
{
    /// <summary>A realistic service: text slides, a song, a Bible passage, an image; edited half-way.</summary>
    [Fact]
    public void PageThroughAServiceAndEditItMidWay()
    {
        var bible = new Bible("TST", "Test Translation", "en", null);
        var reference = BibleReference.Parse("John 3:16-19");
        var passage = new BiblePassage(bible, reference, Enumerable.Range(16, 4).Select(v => new BibleVerse(43, 3, v, new string('x', 80))).ToArray());
        var song = new Song
        {
            Id = 1,
            Title = "Placeholder Hymn",
            CcliNumber = "111",
            Sections =
            [
                new SongSection(SectionKind.Verse, 1, ["v1 a", "v1 b"]),
                new SongSection(SectionKind.Chorus, 1, ["c a", "c b"]),
                new SongSection(SectionKind.Verse, 2, ["v2 a", "v2 b"]),
            ],
            Arrangements = [new Arrangement("Live", ["V1", "R", "V2", "R"])],
        };
        var content = new InMemoryServiceContent().Add(song).Add("TST", reference, passage);
        var theme = Theme.Default with { MaxLinesPerSlide = 4 };
        content.DefaultTheme = theme;
        var welcome = new TextSlidesItem("Welcome", ["Welcome", "Announcements"]);
        var songItem = new SongItem(1, "Live");
        var reading = new BiblePassageItem("TST", reference);
        var image = new ImageItem("/media/end.png");
        var service = new Service { Id = 5, Name = "Sunday", Items = [welcome, songItem, reading, image] };

        using var c = new ShowController();
        c.Execute(new ServiceLoad(ServiceCompiler.Compile(service, content)), Op);

        var forward = new List<string>();
        while (c.Do(new SlideNext()).Status == CommandStatus.Ok)
        {
            forward.Add(c.State.Live!.ItemTitle + "/" + c.State.Live.Label);
            if (forward.Count == 6)
            {
                // Edit mid-way (live: the song's second chorus): drop the welcome, move the song to the end, reset its arrangement.
                SlideRef live = c.State.Live;
                var edited = new Service { Id = 5, Name = "Sunday", Items = [image, reading, songItem with { Arrangement = null }] };
                c.Execute(new ServiceUpdate(ServiceCompiler.Compile(edited, content)), Op);
                Assert.Same(live, c.State.Live);
                break;
            }
        }

        Assert.Equal(["Welcome/1", "Welcome/2", "Placeholder Hymn/V1", "Placeholder Hymn/R", "Placeholder Hymn/V2", "Placeholder Hymn/R"], forward);

        // The song moved to the end and now has the default arrangement (3 slides); the live position (index 3) is past its
        // end, so the service ends here and nothing jumps.
        Assert.Equal("Placeholder Hymn/R", c.State.Live!.ItemTitle + "/" + c.State.Live.Label);
        Assert.Equal(CommandStatus.Unchanged, c.Do(new SlideNext()).Status);

        // Page back through everything with prev: from the song to the reading and the image.
        var back = new List<string>();
        while (c.Do(new SlidePrev()).Status == CommandStatus.Ok)
        {
            back.Add(c.State.Live!.Label);
        }

        Assert.Equal(["V2", "R", "V1", "John 3:18–19", "John 3:16–17", "end"], back);
        Assert.Equal("end", c.State.Live!.Label);
    }

    [Fact]
    public void FullForwardAndBackwardWalkVisitsEverySlideOnce()
    {
        var svc = Service(1, Item("A", 3), Item("B", 1), Item("C", 2));
        using var c = Loaded(svc);
        var fwd = new List<string>();
        while (c.Do(new SlideNext()).Status == CommandStatus.Ok)
        {
            fwd.Add(c.Live());
        }

        var back = new List<string> { c.Live() };
        while (c.Do(new SlidePrev()).Status == CommandStatus.Ok)
        {
            back.Add(c.Live());
        }

        back.Reverse();
        Assert.Equal(fwd, back);
        Assert.Equal(6, fwd.Count);
    }
}
