// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Pfc.Desktop.ViewModels;
using Pfc.Domain;

namespace Pfc.Desktop.Controls;

/// <summary>
/// The canvas of the theme editor: the sample slide with the blocks of the theme. A block is selected with a click, moved by
/// dragging it and resized with its eight handles; it is pulled to the edges, the middle and the safe margins of the slide and to
/// other blocks, except while Alt is held. Shift moves straight or keeps the proportions. The arrow keys move a block 1 pixel, with
/// Shift 10; Delete removes it and Ctrl+D copies it.
/// </summary>
public sealed class ThemeCanvas : Control
{
    private const double HandleSize = 9;
    private const double HandleReach = 8;
    private const double SnapReach = 7;
    private const double DragStart = 3;

    private static readonly BlockEdges[] Handles =
    [
        BlockEdges.Left | BlockEdges.Top, BlockEdges.Right | BlockEdges.Top, BlockEdges.Right | BlockEdges.Bottom, BlockEdges.Left | BlockEdges.Bottom,
        BlockEdges.Top, BlockEdges.Right, BlockEdges.Bottom, BlockEdges.Left,
    ];

    /// <summary>The editor.</summary>
    public static readonly StyledProperty<ThemesViewModel?> EditorProperty = AvaloniaProperty.Register<ThemeCanvas, ThemesViewModel?>(nameof(Editor));

    private BlockEdges _held;
    private bool _moved;
    private Point _pressed;
    private BlockRect _start;
    private IReadOnlyList<double> _linesX = [];
    private IReadOnlyList<double> _linesY = [];
    private double? _guideX;
    private double? _guideY;

    static ThemeCanvas()
    {
        FocusableProperty.OverrideDefaultValue<ThemeCanvas>(true);
        ClipToBoundsProperty.OverrideDefaultValue<ThemeCanvas>(true);
        AffectsRender<ThemeCanvas>(EditorProperty, IsFocusedProperty);
    }

    /// <summary>The editor.</summary>
    public ThemesViewModel? Editor { get => GetValue(EditorProperty); set => SetValue(EditorProperty, value); }

    /// <summary>The slide within the control: 16:9 with room around it for the handles.</summary>
    internal Rect Slide
    {
        get
        {
            Rect room = new Rect(Bounds.Size).Deflate(HandleSize);
            double width = Math.Max(1, Math.Min(room.Width, room.Height * ThemeLayout.CanvasWidth / ThemeLayout.CanvasHeight));
            return room.CenterRect(new Rect(0, 0, width, width * ThemeLayout.CanvasHeight / ThemeLayout.CanvasWidth));
        }
    }

    private double Scale => Slide.Width / ThemeLayout.CanvasWidth;

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == EditorProperty)
        {
            if (change.OldValue is ThemesViewModel old)
            {
                old.PropertyChanged -= OnEditorChanged;
            }

            if (change.NewValue is ThemesViewModel editor && this.IsAttachedToVisualTree())
            {
                editor.PropertyChanged += OnEditorChanged;
            }
        }
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Editor is { } editor)
        {
            editor.PropertyChanged -= OnEditorChanged;
            editor.PropertyChanged += OnEditorChanged;
        }
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (Editor is { } editor)
        {
            editor.PropertyChanged -= OnEditorChanged;
        }
    }

    private void OnEditorChanged(object? sender, PropertyChangedEventArgs e) => InvalidateVisual();

    // ------------------------------------------------------------------ drawing

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // The whole control takes clicks, also next to the slide.
        context.DrawRectangle(Tokens.Brush("Clear"), null, new Rect(Bounds.Size));
        if (Editor is not { } editor)
        {
            return;
        }

        Rect slide = Slide;
        IReadOnlyList<ThemeBlock> blocks = editor.CurrentBlocks;
        IReadOnlyList<SlideBlock> shown = ThemeLayout.Resolve(LayoutOnCanvas(editor), editor.Sample);
        using (context.PushClip(slide))
        {
            SlidePainter.DrawBackground(context, slide, editor.PreviewTheme, InvalidateVisual);
            SlidePainter.DrawBlocks(context, slide, shown, legible: false, InvalidateVisual);
            foreach (ThemeBlock block in blocks)
            {
                bool empty = block.Content == ThemeBlockContent.Picture ? block.ImagePath is null : block.IsText && shown.All(s => s.Block.Id != block.Id);
                if (!block.Hidden && empty)
                {
                    DrawEmpty(context, SlidePainter.RectOf(block, slide), block);
                }
            }
        }

        context.DrawRectangle(null, new Pen(Tokens.Brush("LineSoft"), 1), slide.Inflate(0.5));
        DrawGuides(context, slide);
        if (editor.SelectedBlock is { } selected)
        {
            DrawSelection(context, SlidePainter.RectOf(selected, slide), selected.Locked || selected.Hidden);
        }
    }

    /// <summary>The draft with the layout on the canvas as its only one, so that the sample always uses it.</summary>
    private static Theme LayoutOnCanvas(ThemesViewModel editor) => editor.PreviewTheme with { Blocks = editor.CurrentBlocks, TitleBlocks = null };

    /// <summary>A block that has nothing to show yet: a dashed frame with its name.</summary>
    private static void DrawEmpty(DrawingContext context, Rect rect, ThemeBlock block)
    {
        context.DrawRectangle(Tokens.Brush("Scrim"), new Pen(Tokens.Brush("SlideEdge"), 1) { DashStyle = new DashStyle([4, 3], 0) }, rect.Deflate(0.5));
        var name = new FormattedText(ThemeSamples.ContentName(block.Content), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Inter"), 12, Tokens.Brush("TextOnColor"))
        {
            MaxLineCount = 1,
            MaxTextWidth = Math.Max(1, rect.Width),
            Trimming = TextTrimming.CharacterEllipsis,
        };
        if (rect.Height >= name.Height)
        {
            context.DrawText(name, new Point(rect.X + Math.Max(0, (rect.Width - name.Width) / 2), rect.Y + ((rect.Height - name.Height) / 2)));
        }
    }

    private void DrawGuides(DrawingContext context, Rect slide)
    {
        var pen = new Pen(Tokens.Brush("Warn"), 1);
        if (_guideX is { } gx)
        {
            double x = slide.X + (gx * Scale);
            context.DrawLine(pen, new Point(x, slide.Y), new Point(x, slide.Bottom));
        }

        if (_guideY is { } gy)
        {
            double y = slide.Y + (gy * Scale);
            context.DrawLine(pen, new Point(slide.X, y), new Point(slide.Right, y));
        }
    }

    private void DrawSelection(DrawingContext context, Rect rect, bool still)
    {
        // Light on dark: the frame shows on every colour of slide.
        context.DrawRectangle(null, new Pen(Tokens.Brush("Ink"), 3), rect);
        context.DrawRectangle(null, new Pen(Tokens.Brush(IsFocused ? "AccentText" : "Paper"), 1.5) { DashStyle = still ? new DashStyle([4, 3], 0) : null }, rect);
        if (still)
        {
            return;
        }

        foreach (BlockEdges handle in Handles)
        {
            context.DrawRectangle(Tokens.Brush("Paper"), new Pen(Tokens.Brush("Accent"), 1.5), new Rect(HandleAt(rect, handle), new Size(0, 0)).Inflate(HandleSize / 2));
        }
    }

    private static Point HandleAt(Rect rect, BlockEdges edges) => new(
        edges.HasFlag(BlockEdges.Left) ? rect.X : edges.HasFlag(BlockEdges.Right) ? rect.Right : rect.Center.X,
        edges.HasFlag(BlockEdges.Top) ? rect.Y : edges.HasFlag(BlockEdges.Bottom) ? rect.Bottom : rect.Center.Y);

    // ------------------------------------------------------------------ pointer

    /// <summary>What is under a point: a handle of the selected block, else a block. Locked blocks come last, so a locked panel does not cover the rest.</summary>
    private (ThemeBlock? Block, BlockEdges Edges) HitTest(Point point)
    {
        if (Editor is not { } editor)
        {
            return (null, BlockEdges.None);
        }

        Rect slide = Slide;
        if (editor.SelectedBlock is { Locked: false, Hidden: false } selected)
        {
            Rect rect = SlidePainter.RectOf(selected, slide);
            foreach (BlockEdges handle in Handles)
            {
                Point at = HandleAt(rect, handle);
                if (Math.Abs(at.X - point.X) <= HandleReach && Math.Abs(at.Y - point.Y) <= HandleReach)
                {
                    return (selected, handle);
                }
            }
        }

        ThemeBlock? hit = editor.CurrentBlocks.Where(b => !b.Hidden && SlidePainter.RectOf(b, slide).Contains(point)).OrderBy(b => b.Locked ? 0 : 1).LastOrDefault();
        return (hit, hit is null ? BlockEdges.None : BlockEdges.All);
    }

    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerPressed(e);
        if (Editor is not { } editor || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        Focus();
        Point point = e.GetPosition(this);
        (ThemeBlock? block, BlockEdges edges) = HitTest(point);
        editor.SelectBlock(block?.Id);
        e.Handled = true;
        if (block is null || block.Locked)
        {
            return;
        }

        _held = edges;
        _moved = false;
        _pressed = point;
        _start = BlockRect.Of(block);
        BlockRect[] others = [.. editor.CurrentBlocks.Where(b => b.Id != block.Id && !b.Hidden).Select(BlockRect.Of)];
        _linesX = BlockGeometry.LinesX(others);
        _linesY = BlockGeometry.LinesY(others);
        editor.BeginDrag();
        e.Pointer.Capture(this);
    }

    /// <inheritdoc />
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerMoved(e);
        Point point = e.GetPosition(this);
        if (_held == BlockEdges.None)
        {
            (ThemeBlock? over, BlockEdges edges) = HitTest(point);
            Cursor = CursorFor(over is { Locked: true } ? BlockEdges.None : edges);
            return;
        }

        Vector delta = point - _pressed;
        if (!_moved && Math.Abs(delta.X) < DragStart && Math.Abs(delta.Y) < DragStart)
        {
            return;
        }

        _moved = true;
        double scale = Scale;
        bool free = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        DragResult result = BlockGeometry.Drag(_start, _held, delta.X / scale, delta.Y / scale, _linesX, _linesY, free ? 0 : SnapReach / scale, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        (_guideX, _guideY) = (result.GuideX, result.GuideY);
        Editor?.DragTo(result.Rect);
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerReleased(e);
        EndDrag(cancelled: false);
        e.Pointer.Capture(null);
    }

    /// <inheritdoc />
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndDrag(cancelled: false);
    }

    private void EndDrag(bool cancelled)
    {
        if (_held == BlockEdges.None)
        {
            return;
        }

        _held = BlockEdges.None;
        (_guideX, _guideY) = (null, null);
        Editor?.EndDrag(cancelled);
        InvalidateVisual();
    }

    private static readonly Dictionary<StandardCursorType, Cursor> Cursors = [];

    private static Cursor CursorFor(BlockEdges edges)
    {
        StandardCursorType type = edges switch
        {
            BlockEdges.All => StandardCursorType.SizeAll,
            BlockEdges.Left or BlockEdges.Right => StandardCursorType.SizeWestEast,
            BlockEdges.Top or BlockEdges.Bottom => StandardCursorType.SizeNorthSouth,
            BlockEdges.Left | BlockEdges.Top => StandardCursorType.TopLeftCorner,
            BlockEdges.Right | BlockEdges.Bottom => StandardCursorType.BottomRightCorner,
            BlockEdges.Right | BlockEdges.Top => StandardCursorType.TopRightCorner,
            BlockEdges.Left | BlockEdges.Bottom => StandardCursorType.BottomLeftCorner,
            _ => StandardCursorType.Arrow,
        };
        if (!Cursors.TryGetValue(type, out Cursor? cursor))
        {
            cursor = new Cursor(type);
            Cursors[type] = cursor;
        }

        return cursor;
    }

    // ------------------------------------------------------------------ keys

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnKeyDown(e);
        if (e.Handled || Editor is not { } editor)
        {
            return;
        }

        if (_held != BlockEdges.None)
        {
            // During a drag only Escape does something: the block goes back.
            if (e.Key == Key.Escape)
            {
                EndDrag(cancelled: true);
            }

            e.Handled = true;
            return;
        }

        double step = e.KeyModifiers == KeyModifiers.Shift ? 10 : 1;
        (double dx, double dy) = e.Key switch
        {
            Key.Left => (-step, 0d),
            Key.Right => (step, 0d),
            Key.Up => (0d, -step),
            Key.Down => (0d, step),
            _ => (0d, 0d),
        };
        if ((dx != 0 || dy != 0) && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            editor.Nudge(dx, dy);
            e.Handled = true;
        }
    }
}
