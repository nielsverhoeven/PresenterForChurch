// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
using Pfc.Desktop.Views.Shell;

namespace Pfc.Desktop.Controls;

/// <summary>A colour as text (#RRGGBB, or #AARRGGBB when it is transparent) with a button that opens a colour picker.</summary>
public sealed partial class ColorField : UserControl
{
    /// <summary>The colour as text.</summary>
    public static readonly StyledProperty<string?> ValueProperty =
        AvaloniaProperty.Register<ColorField, string?>(nameof(Value), defaultBindingMode: BindingMode.TwoWay);

    /// <summary>The label above the field.</summary>
    public static readonly StyledProperty<string?> LabelProperty = AvaloniaProperty.Register<ColorField, string?>(nameof(Label));

    private bool _opening;

    /// <summary>Creates the field.</summary>
    public ColorField()
    {
        InitializeComponent();
        MenuBarView.ForwardOutputKeys(Picker, this);
        var popup = (Flyout)Swatch.Flyout!;
        popup.Opening += (_, _) =>
        {
            _opening = true;
            Picker.Color = Color.TryParse(Value?.Trim(), out Color c) ? c : Tokens.Color("Paper");
            _opening = false;
        };
        Picker.ColorChanged += (_, e) =>
        {
            if (!_opening && popup.IsOpen)
            {
                SetCurrentValue(ValueProperty, TextOf(e.NewColor));
            }
        };
    }

    /// <summary>The colour as text.</summary>
    public string? Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    /// <summary>The label above the field.</summary>
    public string? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    private static string TextOf(Color c) => c.A == 255
        ? string.Create(CultureInfo.InvariantCulture, $"#{c.R:X2}{c.G:X2}{c.B:X2}")
        : string.Create(CultureInfo.InvariantCulture, $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}");
}
