// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Pfc.Desktop.Controls;

namespace Pfc.Desktop.Views.Live;

/// <summary>The layer rail: beside the live picture (below each other) or in the strip of a narrow window (rows of three).</summary>
public sealed partial class LayerRailView : UserControl
{
    /// <summary>True to lay the buttons in rows of three (the strip), false for one below the other (the column).</summary>
    public static readonly StyledProperty<bool> AcrossProperty = AvaloniaProperty.Register<LayerRailView, bool>(nameof(Across));

    /// <summary>Creates the view.</summary>
    public LayerRailView()
    {
        InitializeComponent();
        ApplyDirection();
    }

    /// <summary>True to lay the buttons in rows of three (the strip), false for one below the other (the column).</summary>
    public bool Across { get => GetValue(AcrossProperty); set => SetValue(AcrossProperty, value); }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == AcrossProperty)
        {
            ApplyDirection();
        }
    }

    private void ApplyDirection()
    {
        bool across = Across;
        Rail.ItemsPanel = new FuncTemplate<Panel?>(() => across ? new UniformGrid { Columns = 3 } : new UniformGrid { Columns = 1 });
    }
}

/// <summary>Turns the key of a layer icon into its path (the icons are in the styles of the Live area).</summary>
public sealed class LayerIconConverter : IValueConverter
{
    /// <summary>The converter.</summary>
    public static readonly LayerIconConverter Instance = new();

    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string key ? Tokens.Resource(key) as Geometry : null;

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => null;
}
