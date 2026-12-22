// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Show;
using static Pfc.Show.Tests.Helpers;

namespace Pfc.Show.Tests;

/// <summary>One show with a different number of song lines per output.</summary>
public class SongLinesTests
{
    private static CompiledService Songs(SongLines limits)
    {
        static Song Make(long id, string letter) => new()
        {
            Id = id,
            Title = letter,
            Sections = [new SongSection(SectionKind.Verse, 1, [.. Enumerable.Range(1, 8).Select(i => letter + i)]), new SongSection(SectionKind.Chorus, 1, [letter + "r1", letter + "r2"])],
        };
        CompiledServiceItem Compile(string id, Song s) => new(id, ServiceItemKind.Song, s.Title, null, SlideGenerator.ForSong(s, null, Theme.Default, new SlideOptions { Lines = limits }), s.Id);
        return new CompiledService(1, "S", [Compile("A", Make(1, "a")), Compile("B", Make(2, "b"))]);
    }

    private static SceneModel Scene(ShowController c) => SceneBuilder.Build(c.State, _ => Theme.Default);

    private static string Row(ShowController c)
    {
        SceneModel m = Scene(c);
        static string F(string? s) => (s ?? string.Empty).Replace('\n', ' ');
        return $"{F(m.Slide?.Text)} | {F(m.StreamSlide?.Text ?? m.Slide?.Text)} | {F(m.Stage.CurrentText)} > {F(m.Stage.NextText)}";
    }

    [Fact]
    public void Each_click_moves_the_stream_and_every_second_click_the_stage()
    {
        using ShowController c = Loaded(Songs(new SongLines(Stream: 2, Stage: 4)));
        var rows = new List<string>();
        while (c.Do(new SlideNext()).Status == CommandStatus.Ok && rows.Count < 6)
        {
            rows.Add(Row(c));
        }

        Assert.Equal(
        [
            "a1 a2 a3 a4 | a1 a2 | a1 a2 a3 a4 > a5 a6 a7 a8",
            "a1 a2 a3 a4 | a3 a4 | a1 a2 a3 a4 > a5 a6 a7 a8",
            "a5 a6 a7 a8 | a5 a6 | a5 a6 a7 a8 > ar1 ar2",
            "a5 a6 a7 a8 | a7 a8 | a5 a6 a7 a8 > ar1 ar2",
            "ar1 ar2 | ar1 ar2 | ar1 ar2 > b1 b2 b3 b4",
            "b1 b2 b3 b4 | b1 b2 | b1 b2 b3 b4 > b5 b6 b7 b8",
        ], rows);
    }

    /// <summary>The remote and the operator see the next click, also when the stage does not change on it.</summary>
    [Fact]
    public void Next_stays_the_next_click()
    {
        using ShowController c = Loaded(Songs(new SongLines(Stream: 2, Stage: 4)));
        c.Do(new SlideNext());
        Assert.Equal("a3\na4", c.State.Next!.Text);
        Assert.Equal(2, c.State.StageNext!.Index);
        c.Do(new OutputClear(ClearLayer.Slide));
        Assert.Null(c.State.StageNext);
    }

    [Fact]
    public void The_last_text_has_nothing_after_it_on_the_stage()
    {
        using ShowController c = Loaded(Songs(new SongLines(Stream: 1, Stage: 2)));
        c.Do(new SlideGoto("B", 8));
        Assert.Equal("br1\nbr2", Scene(c).Stage.CurrentText);
        Assert.Equal(string.Empty, Scene(c).Stage.NextText);
        Assert.NotNull(c.State.Next);
    }

    [Fact]
    public void Another_number_during_the_show_leaves_the_screen_alone_and_goes_on_after_what_was_shown()
    {
        using ShowController c = Loaded(Songs(SongLines.FollowTheme));
        c.Do(new SlideNext());
        string before = Row(c).Split('>')[0];
        c.Do(new ServiceUpdate(Songs(new SongLines(Stream: 2, Stage: 4))));
        Assert.Equal(before, Row(c).Split('>')[0]);
        Assert.Equal((1, 5), (c.State.Live!.Index, c.State.Live.Count));
        Assert.Equal("a5\na6", c.State.Next!.Text);

        // The stream has shown a5 and a6 only: the slide with a7 and a8 comes, also where a5 and a6 are seen again.
        c.Do(new SlideNext());
        c.Do(new ServiceUpdate(Songs(SongLines.FollowTheme)));
        Assert.Equal(1, c.State.Live!.Index);
        Assert.Equal("a5\na6\na7\na8", c.State.Next!.Text);
        c.Do(new SlideNext());
        Assert.Equal("ar1\nar2", c.State.Next!.Text);
    }

    private static readonly SongLines Two = new(2, 2, 2);
    private static readonly SongLines Whole = new(0, 0, 0);

    [Fact]
    public void More_lines_never_skip_what_was_not_shown_and_going_back_restores_the_place()
    {
        using ShowController c = Loaded(Songs(Two));
        c.Do(new SlideNext());
        c.Do(new ServiceUpdate(Songs(Whole)));
        Assert.Equal("a1\na2", c.State.Live!.Text);
        Assert.StartsWith("a1\na2\na3", c.State.Next!.Text, StringComparison.Ordinal);
        c.Do(new ServiceUpdate(Songs(Two)));
        Assert.Equal("a3\na4", c.State.Next!.Text);
        Assert.Equal(0, c.State.Live!.Index);

        c.Do(new ServiceUpdate(Songs(Whole)));
        c.Do(new SlideNext());
        Assert.Equal("ar1\nar2", c.State.Next!.Text);
    }

    [Fact]
    public void Previous_goes_to_the_slide_before_the_one_that_was_shown()
    {
        using ShowController c = Loaded(Songs(Two));
        c.Do(new SlideGoto("A", 2));
        c.Do(new ServiceUpdate(Songs(new SongLines(4, 4, 4))));
        Assert.Equal("a5\na6\na7\na8", c.State.Next!.Text);
        c.Do(new SlidePrev());
        Assert.Equal("a1\na2\na3\na4", c.State.Live!.Text);
    }

    [Fact]
    public void The_preview_moves_with_the_division()
    {
        using ShowController c = Loaded(Songs(Two));
        c.Do(new PreviewSelect("A", 2));
        c.Do(new ServiceUpdate(Songs(new SongLines(4, 4, 4))));
        Assert.Equal((1, "a5\na6\na7\na8"), (c.State.Preview!.Index, c.State.Preview.Text));
        c.Do(new Take());
        Assert.Equal("a5\na6\na7\na8", c.State.Live!.Text);
        Assert.Equal("ar1\nar2", c.State.Next!.Text);
    }

    [Fact]
    public void The_place_survives_another_service_and_an_undo_with_another_division()
    {
        var four = new SongLines(4, 4, 4);
        using ShowController c = Loaded(Songs(Two));
        c.Do(new SlideGoto("A", 3));
        c.Do(new ServiceLoad(new CompiledService(2, "Other", [])));
        c.Do(new ServiceLoad(Songs(four)));
        Assert.Equal("ar1\nar2", c.State.Next!.Text);
        Assert.Equal(1, c.State.Live!.Index);

        c.Do(new ServiceUpdate(Songs(Two)));
        c.Do(new ServiceUpdate(new CompiledService(1, "S", [Songs(Two).Items[1]])));
        c.Do(new ServiceUpdate(Songs(four)));
        Assert.Equal("ar1\nar2", c.State.Next!.Text);
    }

    [Fact]
    public void Next_on_the_stage_has_the_lines_that_the_stage_did_not_show()
    {
        using ShowController c = Loaded(Songs(new SongLines(4, 4, 4)));
        c.Do(new SlideNext());
        c.Do(new ServiceUpdate(Songs(new SongLines(4, 4, 8))));
        Assert.Equal("a1\na2\na3\na4", Scene(c).Stage.CurrentText);
        Assert.Contains("a5\na6\na7\na8", Scene(c).Stage.NextText, StringComparison.Ordinal);
        c.Do(new SlideNext());
        Assert.Equal("ar1\nar2", Scene(c).Stage.NextText);
    }

    /// <summary>Whatever the numbers were and become, from any click: every line after the shown ones is still shown.</summary>
    [Fact]
    public void No_change_of_the_numbers_ever_skips_a_line()
    {
        int[] options = [0, 1, 2, 3, 4, 5, 8];
        foreach (int from in options)
        {
            foreach (int to in options)
            {
                int clicks = Songs(new SongLines(from, from, from)).Items[0].Slides.Count;
                for (int at = 0; at < clicks; at++)
                {
                    using ShowController c = Loaded(Songs(new SongLines(from, from, from)));
                    c.Do(new SlideGoto("A", at));
                    var due = Songs(new SongLines(from, from, from)).Items[0].Slides.Skip(at + 1).SelectMany(s => s.Text.Split('\n')).ToList();
                    c.Do(new ServiceUpdate(Songs(new SongLines(to, to, to))));
                    var seen = new List<string>();
                    while (c.State.Next?.ItemId == "A")
                    {
                        c.Do(new SlideNext());
                        seen.AddRange(c.State.Live!.Text.Split('\n'));
                    }

                    Assert.Equal(due, seen.Skip(seen.Count - due.Count));
                }
            }
        }
    }

    /// <summary>A theme with blocks draws only its blocks, so the lines and the slide number of each output must be in them.</summary>
    [Fact]
    public void Blocks_of_a_theme_get_the_lines_and_the_number_of_each_output()
    {
        Theme theme = Theme.Default with
        {
            Blocks =
            [
                new ThemeBlock { Id = "t", Content = ThemeBlockContent.Text, Width = 100, Height = 100, Style = Theme.Default.Text },
                new ThemeBlock { Id = "n", Content = ThemeBlockContent.SlideNumber, Width = 100, Height = 100, Style = Theme.Default.Text },
            ],
        };
        using ShowController c = Loaded(Songs(new SongLines(Stream: 2, Stage: 4)));
        var rows = new List<string>();
        for (int i = 0; i < 5; i++)
        {
            c.Do(new SlideNext());
            SceneModel m = SceneBuilder.Build(c.State, _ => theme);
            static string F(SlideScene s) => string.Join(' ', s.Blocks!.Select(b => b.Text!.Replace('\n', ' ')));
            rows.Add(F(m.Slide!) + " | " + F(m.StreamSlide ?? m.Slide!));
        }

        Assert.Equal(
        [
            "a1 a2 a3 a4 1 / 3 | a1 a2 1 / 5",
            "a1 a2 a3 a4 1 / 3 | a3 a4 2 / 5",
            "a5 a6 a7 a8 2 / 3 | a5 a6 3 / 5",
            "a5 a6 a7 a8 2 / 3 | a7 a8 4 / 5",
            "ar1 ar2 3 / 3 | ar1 ar2 5 / 5",
        ], rows);
    }
}
