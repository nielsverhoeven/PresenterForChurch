// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Pfc.Desktop.Controls;

/// <summary>
/// One of the project's own line icons (<c>Styles/Icons.axaml</c>): a 24 × 24 path stroked 1.8 px wide with round ends,
/// scaled to the size of the control and drawn in the inherited foreground colour.
/// </summary>
public sealed class Icon : Control
{
    private const double GridSize = 24;
    private const double StrokeWidth = 1.8;

    /// <summary>The icon path, on the 24 × 24 grid.</summary>
    public static readonly StyledProperty<Geometry?> DataProperty = AvaloniaProperty.Register<Icon, Geometry?>(nameof(Data));

    /// <summary>The colour of the lines (inherited from the surrounding text colour).</summary>
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<Icon>();

    static Icon()
    {
        AffectsRender<Icon>(DataProperty, ForegroundProperty);
        WidthProperty.OverrideDefaultValue<Icon>(16);
        HeightProperty.OverrideDefaultValue<Icon>(16);
        IsHitTestVisibleProperty.OverrideDefaultValue<Icon>(false);
    }

    /// <summary>The icon path.</summary>
    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }

    /// <summary>The colour of the lines.</summary>
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        if (Data is not { } data || Foreground is not { } brush)
        {
            return;
        }

        double side = Math.Min(Bounds.Width, Bounds.Height);
        if (side < 2)
        {
            return;
        }

        // The stroke keeps its optical weight on small icons: 1.8 px at 24 px, never thinner than 1.2 px on screen.
        double scale = side / GridSize;
        double stroke = Math.Max(StrokeWidth, 1.2 / scale);
        var pen = new Pen(brush, stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        Matrix transform = Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation((Bounds.Width - side) / 2, (Bounds.Height - side) / 2);
        using (context.PushTransform(transform))
        {
            context.DrawGeometry(null, pen, data);
        }
    }
}
