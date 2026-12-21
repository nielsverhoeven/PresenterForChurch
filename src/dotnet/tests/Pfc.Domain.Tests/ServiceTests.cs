// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using Pfc.Domain;

namespace Pfc.Domain.Tests;

public class ServiceTests
{
    [Fact]
    public void ItemsRoundTripThroughPolymorphicJson()
    {
        ServiceItem[] items =
        [
            new SongItem(5, "Live") { ThemeId = 2 },
            new BiblePassageItem("NBV21", BibleReference.Parse("Joh 3:16-21")),
            new TextSlidesItem("Welcome", ["a", "b"]),
            new ImageItem("/x/y.png", "Y"),
        ];
        string json = JsonSerializer.Serialize<IReadOnlyList<ServiceItem>>(items);
        var back = JsonSerializer.Deserialize<List<ServiceItem>>(json)!;
        Assert.Equal(4, back.Count);
        Assert.Equal(items[0], back[0]);
        Assert.Equal(items[1], back[1]);
        Assert.Equal("Welcome", ((TextSlidesItem)back[2]).Title);
        Assert.Equal(["a", "b"], ((TextSlidesItem)back[2]).Slides);
        Assert.Equal(items[3], back[3]);
        Assert.Equal(items.Select(i => i.Id), back.Select(i => i.Id));
    }

    [Fact]
    public void CompilesServiceWithAllKinds()
    {
        var bible = new Bible("TST", "Test", "en", null);
        var reference = BibleReference.Parse("John 3:16-17");
        var content = new InMemoryServiceContent()
            .Add(TestData.SampleSong())
            .Add("TST", reference, new BiblePassage(bible, reference, [new BibleVerse(43, 3, 16, "aaa"), new BibleVerse(43, 3, 17, "bbb")]));
        var service = new Service
        {
            Id = 3,
            Name = "Sunday",
            Items =
            [
                new TextSlidesItem("Welcome", ["Welcome!"]),
                new SongItem(7),
                new BiblePassageItem("TST", reference),
                new ImageItem("/p/pic.jpg"),
                new SongItem(999),
            ],
        };
        CompiledService c = ServiceCompiler.Compile(service, content);
        Assert.Equal(5, c.Items.Count);
        Assert.Equal("Placeholder Hymn", c.Items[1].Title);
        Assert.Equal(7, c.Items[1].SongId);
        Assert.Equal("123456", c.Items[1].CcliNumber);
        Assert.Equal(3, c.Items[1].Slides.Count);
        Assert.Equal("John 3:16–17 (Test)", c.Items[2].Title);
        Assert.Single(c.Items[3].Slides);
        Assert.Empty(c.Items[4].Slides);
        Assert.NotNull(c.Items[4].Problem);
    }

    [Fact]
    public void ThemeOverrideDrivesSplitting()
    {
        var narrow = Theme.Default with { Id = 9, MaxLinesPerSlide = 2 };
        var content = new InMemoryServiceContent().Add(TestData.SampleSong(verseLines: 4)).Add(narrow);
        var item = new SongItem(7) { ThemeId = 9 };
        Assert.Equal(["V1", "V1b", "R", "V2"], ServiceCompiler.CompileItem(item, content).Slides.Select(s => s.Label));
    }

    [Fact]
    public void SectionLabels()
    {
        Assert.Equal("V3", SongSection.LabelFor(SectionKind.Verse, 3));
        Assert.Equal("R", SongSection.LabelFor(SectionKind.Chorus, 1));
        Assert.Equal("R2", SongSection.LabelFor(SectionKind.Chorus, 2));
        Assert.Equal("B", SongSection.LabelFor(SectionKind.Bridge, 1));
        Assert.Equal("PC", SongSection.LabelFor(SectionKind.PreChorus, 1));
        Assert.Equal("Tag", SongSection.LabelFor(SectionKind.Other, 1, "Tag"));
    }
}
