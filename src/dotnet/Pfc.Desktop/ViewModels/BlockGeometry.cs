// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;

namespace Pfc.Desktop.ViewModels;

/// <summary>Position and size of a block on the 1920×1080 reference canvas.</summary>
public readonly record struct BlockRect(double X, double Y, double Width, double Height)
{
    /// <summary>Right edge.</summary>
    public double Right => X + Width;

    /// <summary>Bottom edge.</summary>
    public double Bottom => Y + Height;

    /// <summary>The rectangle of a block.</summary>
    public static BlockRect Of(ThemeBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        return new BlockRect(block.X, block.Y, block.Width, block.Height);
    }
}

/// <summary>What a drag on the canvas holds: the edges that move. All four together = the block itself.</summary>
[Flags]
public enum BlockEdges
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>Left edge.</summary>
    Left = 1,

    /// <summary>Top edge.</summary>
    Top = 2,

    /// <summary>Right edge.</summary>
    Right = 4,

    /// <summary>Bottom edge.</summary>
    Bottom = 8,

    /// <summary>The whole block.</summary>
    All = Left | Top | Right | Bottom,
}

/// <summary>The outcome of a drag: the new rectangle and the lines it was pulled to.</summary>
public readonly record struct DragResult(BlockRect Rect, double? GuideX, double? GuideY);

/// <summary>The arithmetic of moving and resizing blocks, in pixels of the reference canvas.</summary>
public static class BlockGeometry
{
    /// <summary>Smallest width and height that a drag gives.</summary>
    public const double MinimumSize = 20;

    /// <summary>Largest width that a drag gives.</summary>
    public const double MaximumWidth = 2 * ThemeLayout.CanvasWidth;

    /// <summary>Largest height that a drag gives.</summary>
    public const double MaximumHeight = 2 * ThemeLayout.CanvasHeight;

    /// <summary>What stays inside the canvas of a block that is moved out of it.</summary>
    public const double MinimumVisible = 40;

    /// <summary>The safe margin: 5 % of the canvas on every side.</summary>
    public const double SafeMargin = 0.05;

    /// <summary>The vertical lines (x) a block is pulled to: edges, middle and safe margins of the canvas, edges and middles of the other blocks.</summary>
    public static IReadOnlyList<double> LinesX(IEnumerable<BlockRect> others)
    {
        ArgumentNullException.ThrowIfNull(others);
        return [.. Lines(ThemeLayout.CanvasWidth), .. others.SelectMany(o => new[] { o.X, o.X + (o.Width / 2), o.Right })];
    }

    /// <summary>The horizontal lines (y) a block is pulled to.</summary>
    public static IReadOnlyList<double> LinesY(IEnumerable<BlockRect> others)
    {
        ArgumentNullException.ThrowIfNull(others);
        return [.. Lines(ThemeLayout.CanvasHeight), .. others.SelectMany(o => new[] { o.Y, o.Y + (o.Height / 2), o.Bottom })];
    }

    private static double[] Lines(double size) => [0, size / 2, size, size * SafeMargin, size * (1 - SafeMargin)];

    /// <summary>
    /// Moves the edges of a block. Without <paramref name="reach"/> (0) nothing is pulled to a line. <paramref name="straight"/>
    /// keeps a move horizontal or vertical and the proportions of a block that is dragged by a corner.
    /// </summary>
    public static DragResult Drag(BlockRect start, BlockEdges edges, double dx, double dy, IReadOnlyList<double> linesX, IReadOnlyList<double> linesY, double reach, bool straight)
    {
        ArgumentNullException.ThrowIfNull(linesX);
        ArgumentNullException.ThrowIfNull(linesY);
        if (edges == BlockEdges.All)
        {
            if (straight)
            {
                (dx, dy) = Math.Abs(dx) >= Math.Abs(dy) ? (dx, 0d) : (0d, dy);
            }

            (double x, double? gx) = straight && dx == 0 ? (start.X, null) : Pull(start.X + dx, start.Width, linesX, reach);
            (double y, double? gy) = straight && dy == 0 ? (start.Y, null) : Pull(start.Y + dy, start.Height, linesY, reach);
            return new DragResult(KeepVisible(new BlockRect(Math.Round(x), Math.Round(y), start.Width, start.Height)), gx, gy);
        }

        bool corner = (edges & (BlockEdges.Left | BlockEdges.Right)) != 0 && (edges & (BlockEdges.Top | BlockEdges.Bottom)) != 0;
        if (straight && corner && start is { Width: > 0, Height: > 0 })
        {
            // The mouse is projected on the diagonal, so that a flat block does not explode when it is pulled a little up or down.
            double wide = edges.HasFlag(BlockEdges.Left) ? -dx : dx;
            double high = edges.HasFlag(BlockEdges.Top) ? -dy : dy;
            double wanted = 1 + (((wide * start.Width) + (high * start.Height)) / ((start.Width * start.Width) + (start.Height * start.Height)));
            double least = Math.Min(1, Math.Max(MinimumSize / start.Width, MinimumSize / start.Height));
            double factor = Math.Clamp(wanted, least, Math.Max(1, Math.Min(MaximumWidth / start.Width, MaximumHeight / start.Height)));
            double width = Math.Round(start.Width * factor);
            double height = Math.Round(start.Height * factor);
            return new DragResult(
                new BlockRect(edges.HasFlag(BlockEdges.Left) ? start.Right - width : start.X, edges.HasFlag(BlockEdges.Top) ? start.Bottom - height : start.Y, width, height),
                null, null);
        }

        (double left, double right, double? lineX) = Edge(start.X, start.Right, edges.HasFlag(BlockEdges.Left), edges.HasFlag(BlockEdges.Right), dx, linesX, reach, MaximumWidth);
        (double top, double bottom, double? lineY) = Edge(start.Y, start.Bottom, edges.HasFlag(BlockEdges.Top), edges.HasFlag(BlockEdges.Bottom), dy, linesY, reach, MaximumHeight);
        return new DragResult(KeepVisible(new BlockRect(left, top, right - left, bottom - top)), lineX, lineY);
    }

    /// <summary>Pushes a block back when less than <see cref="MinimumVisible"/> pixels of it are inside the canvas.</summary>
    public static BlockRect KeepVisible(BlockRect r)
    {
        double w = Math.Min(MinimumVisible, r.Width);
        double h = Math.Min(MinimumVisible, r.Height);
        return r with
        {
            X = Math.Clamp(r.X, w - r.Width, ThemeLayout.CanvasWidth - w),
            Y = Math.Clamp(r.Y, h - r.Height, ThemeLayout.CanvasHeight - h),
        };
    }

    private static (double Start, double End, double? Line) Edge(double start, double end, bool movesStart, bool movesEnd, double delta, IReadOnlyList<double> lines, double reach, double most)
    {
        if (!movesStart && !movesEnd)
        {
            return (start, end, null);
        }

        double wanted = (movesStart ? start : end) + delta;
        (double pulled, double? line) = Pull(wanted, 0, lines, reach);
        pulled = Math.Round(pulled);
        double value = movesStart ? Math.Clamp(pulled, end - most, end - Math.Min(MinimumSize, end - start)) : Math.Clamp(pulled, start + Math.Min(MinimumSize, end - start), start + most);
        line = value == pulled ? line : null;
        return movesStart ? (value, end, line) : (start, value, line);
    }

    /// <summary>Moves a span so that its start, middle or end is on the nearest line within reach.</summary>
    private static (double Position, double? Line) Pull(double position, double size, IReadOnlyList<double> lines, double reach)
    {
        double best = double.MaxValue;
        double? on = null;
        foreach (double line in lines)
        {
            foreach (double anchor in size == 0 ? (ReadOnlySpan<double>)[0] : [0, size / 2, size])
            {
                double distance = line - (position + anchor);
                if (Math.Abs(distance) <= reach && Math.Abs(distance) < Math.Abs(best))
                {
                    (best, on) = (distance, line);
                }
            }
        }

        return reach > 0 && on is not null ? (position + best, on) : (position, null);
    }
}
