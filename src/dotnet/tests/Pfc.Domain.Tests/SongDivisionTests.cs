// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;

namespace Pfc.Domain.Tests;

public class SongDivisionTests
{
    private static IReadOnlyList<Slide> Slides(int lines, SongLines limits, int themeLines = 4)
    {
        var song = new Song { Title = "T", Sections = [new SongSection(SectionKind.Verse, 1, [.. Enumerable.Range(1, lines).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture))])] };
        return SlideGenerator.ForSong(song, null, Theme.Default with { MaxLinesPerSlide = themeLines }, new SlideOptions { Lines = limits });
    }

    private static string Flat(string text) => text.Replace('\n', ' ');

    private static string[] Stage(IReadOnlyList<Slide> slides) => [.. slides.Select(s => Flat(s.Views?.Stage.Text ?? s.Text))];

    private static string[] Stream(IReadOnlyList<Slide> slides) => [.. slides.Select(s => Flat(s.Views?.Stream.Text ?? s.Text))];

    private static string[] Audience(IReadOnlyList<Slide> slides) => [.. slides.Select(s => Flat(s.Views?.Audience.Text ?? s.Text))];

    [Fact]
    public void The_output_with_the_fewest_lines_sets_the_clicks_and_the_stage_keeps_its_block()
    {
        IReadOnlyList<Slide> slides = Slides(8, new SongLines(Stream: 2, Stage: 4));
        Assert.Equal(["V1", "V1b", "V1c", "V1d"], slides.Select(s => s.Label));
        Assert.Equal(["1 2", "3 4", "5 6", "7 8"], slides.Select(s => Flat(s.Text)));
        Assert.Equal(["1 2", "3 4", "5 6", "7 8"], Stream(slides));
        Assert.Equal(["1 2 3 4", "1 2 3 4", "5 6 7 8", "5 6 7 8"], Stage(slides));
        Assert.Equal(["1 2 3 4", "1 2 3 4", "5 6 7 8", "5 6 7 8"], Audience(slides));
        Assert.Equal([1, 0, 1, 0], slides.Select(s => s.Views!.Stage.StepsLeft));
    }

    [Fact]
    public void An_uneven_section_ends_with_what_is_left()
    {
        IReadOnlyList<Slide> slides = Slides(7, new SongLines(Stream: 2, Stage: 4));
        Assert.Equal(["1 2", "3 4", "5 6", "7"], Stream(slides));
        Assert.Equal(["1 2 3 4", "1 2 3 4", "5 6 7", "5 6 7"], Stage(slides));
    }

    [Fact]
    public void Numbers_that_do_not_fit_in_each_other_never_split_a_click()
    {
        IReadOnlyList<Slide> slides = Slides(6, new SongLines(2, 2, 3));
        Assert.Equal(["1 2", "3 4", "5 6"], Stage(slides));
        Assert.All(slides, s => Assert.Null(s.Views));
    }

    [Fact]
    public void Zero_is_the_whole_section()
    {
        IReadOnlyList<Slide> slides = Slides(5, new SongLines(Stream: 2, Stage: 0));
        Assert.All(Stage(slides), t => Assert.Equal("1 2 3 4 5", t));
        Assert.Equal([2, 1, 0], slides.Select(s => s.Views!.Stage.StepsLeft));
    }

    [Fact]
    public void Without_own_numbers_the_theme_divides_as_before()
    {
        IReadOnlyList<Slide> slides = Slides(6, SongLines.FollowTheme);
        Assert.Equal(["1 2 3", "4 5 6"], slides.Select(s => Flat(s.Text)));
        Assert.All(slides, s => Assert.Null(s.Views));
    }

    /// <summary>For every combination: each line is shown once per block, no output shows more than its number, and each click's lines are on every output.</summary>
    [Fact]
    public void Every_combination_keeps_the_rules()
    {
        int?[] options = [null, 0, 1, 2, 3, 4, 5, 6, 12];
        for (int lines = 1; lines <= 14; lines++)
        {
            foreach (int? a in options)
            {
                foreach (int? s in options)
                {
                    foreach (int? t in options)
                    {
                        IReadOnlyList<Slide> slides = Slides(lines, new SongLines(a, s, t));
                        Assert.Equal(Enumerable.Range(1, lines), slides.SelectMany(x => x.Text.Split('\n')).Select(int.Parse));
                        foreach ((int? limit, string[] shown) in new[] { (a, Audience(slides)), (s, Stream(slides)), (t, Stage(slides)) })
                        {
                            int most = (limit ?? 4) == 0 ? lines : limit ?? 4;
                            for (int i = 0; i < slides.Count; i++)
                            {
                                Assert.InRange(shown[i].Split(' ').Length, 1, most);
                                Assert.Contains(" " + Flat(slides[i].Text) + " ", " " + shown[i] + " ", StringComparison.Ordinal);
                            }

                            Assert.Equal(Enumerable.Range(1, lines), shown.Distinct().SelectMany(x => x.Split(' ')).Select(int.Parse));
                        }
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("x", null)]
    [InlineData("-1", null)]
    [InlineData("13", null)]
    [InlineData("0", 0)]
    [InlineData("4", 4)]
    public void Stored_values(string? text, int? expected) => Assert.Equal(expected, SongLines.Parse(text));
}
