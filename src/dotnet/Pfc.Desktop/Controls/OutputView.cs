// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Pfc.Desktop.Resources;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Controls;

/// <summary>A small, read-only view of one output: the preview bitmap (over a checkerboard when it has alpha) or "no signal".</summary>
public sealed class OutputView : Control
{
    /// <summary>The view model that owns the bitmap.</summary>
    public static readonly StyledProperty<OutputViewViewModel?> SourceProperty = AvaloniaProperty.Register<OutputView, OutputViewViewModel?>(nameof(Source));

    private static readonly IBrush Dark = new SolidColorBrush(Color.Parse("#2A2F38"));
    private static readonly IBrush Light = new SolidColorBrush(Color.Parse("#3A404C"));
    private OutputViewViewModel? _attached;

    static OutputView()
    {
        AffectsRender<OutputView>(SourceProperty);
        SourceProperty.Changed.AddClassHandler<OutputView>((view, e) => view.Attach(e.NewValue as OutputViewViewModel));
    }

    /// <summary>The view model.</summary>
    public OutputViewViewModel? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }

    private void Attach(OutputViewViewModel? vm)
    {
        if (_attached is not null)
        {
            _attached.FrameChanged -= InvalidateVisual;
        }

        _attached = vm;
        if (vm is not null)
        {
            vm.FrameChanged += InvalidateVisual;
        }
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        var rect = new Rect(Bounds.Size);
        var round = new RoundedRect(rect, 4);
        OutputViewViewModel? vm = Source;
        using (context.PushClip(rect))
        {
            if (vm is { HasSignal: true, Bitmap: { } bmp })
            {
                if (vm.HasAlpha)
                {
                    DrawChecker(context, rect);
                }
                else
                {
                    context.DrawRectangle(Brushes.Black, null, round);
                }

                context.DrawImage(bmp, new Rect(bmp.Size), rect);
                if (vm.IsStale)
                {
                    // The engine stopped giving signs of life: the last picture is not what is on the screen any more.
                    context.DrawRectangle(new SolidColorBrush(Color.FromArgb(190, 10, 12, 16)), null, round);
                    DrawCentered(context, rect, Loc.Get("Live.NoSignal"), "#E8EBF0");
                }
            }
            else
            {
                context.DrawRectangle(new SolidColorBrush(Color.Parse("#0A0C10")), null, round);
                DrawCentered(context, rect, Loc.Get("Live.NoSignal"), "#A3ABB8");
            }
        }

        context.DrawRectangle(null, new Pen(new SolidColorBrush(Color.Parse("#303744")), 1), new RoundedRect(rect.Deflate(0.5), 4));
    }

    private static void DrawCentered(DrawingContext context, Rect rect, string text, string colour)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Inter"), 12, new SolidColorBrush(Color.Parse(colour)));
        context.DrawText(ft, new Point((rect.Width - ft.Width) / 2, (rect.Height - ft.Height) / 2));
    }

    private static void DrawChecker(DrawingContext context, Rect rect)
    {
        const double cell = 8;
        context.DrawRectangle(Dark, null, rect);
        for (double y = 0; y < rect.Height; y += cell)
        {
            for (double x = ((int)(y / cell) % 2) * cell; x < rect.Width; x += cell * 2)
            {
                context.DrawRectangle(Light, null, new Rect(x, y, cell, cell));
            }
        }
    }
}
