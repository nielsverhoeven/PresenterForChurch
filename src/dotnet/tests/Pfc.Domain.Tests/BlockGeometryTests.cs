// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain.ThemeEditing;

namespace Pfc.Domain.Tests;

public class BlockGeometryTests
{
    private static readonly BlockRect Start = new(400, 300, 200, 100);

    private static DragResult Drag(BlockEdges edges, double dx, double dy, double reach = 0, bool straight = false, params BlockRect[] others) =>
        BlockGeometry.Drag(Start, edges, dx, dy, BlockGeometry.LinesX(others), BlockGeometry.LinesY(others), reach, straight);

    [Fact]
    public void A_move_keeps_the_size_and_is_pulled_to_the_middle_the_edges_and_other_blocks()
    {
        Assert.Equal(new BlockRect(437, 321, 200, 100), Drag(BlockEdges.All, 37, 21).Rect);

        DragResult middle = Drag(BlockEdges.All, 455, 0, reach: 10);
        Assert.Equal((860d, 960d), (middle.Rect.X, middle.GuideX));
        DragResult edge = Drag(BlockEdges.All, -396, -299, reach: 10);
        Assert.Equal((0d, 0d), (edge.Rect.X, edge.Rect.Y));
        DragResult other = Drag(BlockEdges.All, 303, 0, reach: 10, others: new BlockRect(900, 700, 77, 33));
        Assert.Equal((700d, 900d), (other.Rect.X, other.GuideX));
    }

    [Fact]
    public void Shift_moves_in_one_direction()
    {
        Assert.Equal((450d, 300d), (Drag(BlockEdges.All, 50, 20, straight: true).Rect.X, Drag(BlockEdges.All, 50, 20, straight: true).Rect.Y));
        Assert.Equal(new BlockRect(400, 360, 200, 100), Drag(BlockEdges.All, 50, 60, straight: true).Rect);
    }

    [Fact]
    public void A_handle_moves_its_edges_only_and_never_turns_the_block_inside_out()
    {
        Assert.Equal(new BlockRect(400, 300, 260, 100), Drag(BlockEdges.Right, 60, 40).Rect);
        Assert.Equal(new BlockRect(380, 290, 220, 110), Drag(BlockEdges.Left | BlockEdges.Top, -20, -10).Rect);
        Assert.Equal(new BlockRect(580, 300, 20, 100), Drag(BlockEdges.Left, 5000, 0).Rect);
        Assert.Equal(new BlockRect(400, 300, 200, 20), Drag(BlockEdges.Bottom, 0, -5000).Rect);
    }

    [Fact]
    public void Shift_keeps_the_proportions_with_the_opposite_corner_in_place()
    {
        Assert.Equal(new BlockRect(400, 300, 400, 200), Drag(BlockEdges.Right | BlockEdges.Bottom, 200, 100, straight: true).Rect);
        Assert.Equal(new BlockRect(300, 250, 300, 150), Drag(BlockEdges.Left | BlockEdges.Top, -100, -50, straight: true).Rect);
        BlockRect small = Drag(BlockEdges.Right | BlockEdges.Bottom, -5000, -5000, straight: true).Rect;
        Assert.Equal((40d, 20d), (small.Width, small.Height));
    }

    [Fact]
    public void Whatever_is_dragged_stays_a_block_that_can_be_saved()
    {
        var line = new BlockRect(120, 140, 1680, 4);
        BlockRect flat = BlockGeometry.Drag(line, BlockEdges.Right | BlockEdges.Bottom, 0, 100, [], [], 0, true).Rect;
        Assert.InRange(flat.Width, 1680, 1685);
        foreach (BlockEdges edges in Enum.GetValues<BlockEdges>().Append(BlockEdges.Right | BlockEdges.Bottom).Append(BlockEdges.Left | BlockEdges.Top))
        {
            foreach (BlockRect start in new[] { line, Start })
            {
                foreach (double far in new[] { -9e4, 9e4 })
                {
                    foreach (bool straight in new[] { false, true })
                    {
                        BlockRect r = BlockGeometry.Drag(start, edges, far, far, [], [], 0, straight).Rect;
                        Assert.True(ThemeLayout.AreValid([new ThemeBlock { Content = ThemeBlockContent.Shape, X = r.X, Y = r.Y, Width = r.Width, Height = r.Height }]), edges + " " + r);
                    }
                }
            }
        }
    }

    [Fact]
    public void A_block_cannot_get_lost_outside_the_slide()
    {
        BlockRect right = Drag(BlockEdges.All, 9000, 9000).Rect;
        Assert.Equal((1880d, 1040d), (right.X, right.Y));
        BlockRect left = Drag(BlockEdges.All, -9000, -9000).Rect;
        Assert.Equal((-160d, -60d), (left.X, left.Y));
    }

    private sealed record Case(BlockRect Start, BlockRect[] Others, BlockEdges Edges, double Dx, double Dy, double Reach, bool Straight, BlockRect Rect, double? GuideX, double? GuideY);

    /// <summary>The web application has the same arithmetic in JavaScript (<c>wwwroot/js/theme-geometry.js</c>), tested with the same file.</summary>
    [Fact]
    public void The_shared_cases_give_the_answers_of_the_web_application()
    {
        using Stream file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "theme-geometry-cases.json"));
        Case[] cases = System.Text.Json.JsonSerializer.Deserialize<Case[]>(file, System.Text.Json.JsonSerializerOptions.Web)!;
        Assert.True(cases.Length > 100);
        Assert.All(cases, c =>
        {
            DragResult result = BlockGeometry.Drag(c.Start, c.Edges, c.Dx, c.Dy, BlockGeometry.LinesX(c.Others), BlockGeometry.LinesY(c.Others), c.Reach, c.Straight);
            Assert.Equal((c.Rect, c.GuideX, c.GuideY), (result.Rect, result.GuideX, result.GuideY));
        });
    }
}
