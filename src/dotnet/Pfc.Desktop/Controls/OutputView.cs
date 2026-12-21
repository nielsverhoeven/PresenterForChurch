// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Pfc.Desktop.Resources;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Controls;

/// <summary>
/// A read-only picture of one output: the preview bitmap (over a checkerboard when it has alpha) or "no signal". While the
/// control is on screen it tells its view model that somebody is watching, so that only pictures that are shown are copied.
/// </summary>
public sealed class OutputView : Control
{
    /// <summary>The view model that owns the bitmap.</summary>
    public static readonly StyledProperty<OutputViewViewModel?> SourceProperty = AvaloniaProperty.Register<OutputView, OutputViewViewModel?>(nameof(Source));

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
            _attached.RemoveWatcher(IsOnScreen);
        }

        _attached = vm;
        if (vm is not null)
        {
            vm.FrameChanged += InvalidateVisual;
            vm.AddWatcher(IsOnScreen);
        }
    }

    // Asked by the view model on every tick of the preview timer: is this picture on screen now?
    private bool IsOnScreen() => IsEffectivelyVisible && TopLevel.GetTopLevel(this) is not null;

    /// <summary>Without a fixed size the view takes the width it gets and keeps 16:9.</summary>
    protected override Size MeasureOverride(Size availableSize) =>
        double.IsFinite(availableSize.Width) ? new Size(availableSize.Width, Math.Round(availableSize.Width * 9 / 16)) : default;

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        var rect = new Rect(Bounds.Size);
        var round = new RoundedRect(rect, 0);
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
                    context.DrawRectangle(Tokens.Brush("Ink"), null, round);
                }

                context.DrawImage(bmp, new Rect(bmp.Size), rect);
                if (vm.IsStale)
                {
                    // The engine stopped giving signs of life: the last picture is not what is on the screen any more.
                    context.DrawRectangle(Tokens.Brush("Scrim"), null, round);
                    DrawCentered(context, rect, Loc.Get("Live.NoSignal"), "TextStrong");
                }
            }
            else
            {
                context.DrawRectangle(Tokens.Brush("Bg0"), null, round);
                DrawCentered(context, rect, Loc.Get("Live.NoSignal"), "TextMuted");
            }
        }
    }

    private static void DrawCentered(DrawingContext context, Rect rect, string text, string token)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Inter"), 12, Tokens.Brush(token));
        context.DrawText(ft, new Point((rect.Width - ft.Width) / 2, (rect.Height - ft.Height) / 2));
    }

    private static void DrawChecker(DrawingContext context, Rect rect)
    {
        const double cell = 8;
        IBrush light = Tokens.Brush("Bg4");
        context.DrawRectangle(Tokens.Brush("Bg2"), null, rect);
        for (double y = 0; y < rect.Height; y += cell)
        {
            for (double x = ((int)(y / cell) % 2) * cell; x < rect.Width; x += cell * 2)
            {
                context.DrawRectangle(light, null, new Rect(x, y, cell, cell));
            }
        }
    }
}
