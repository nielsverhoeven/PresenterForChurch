// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Data.Converters;
using Avalonia.Media;
using Pfc.Desktop.Controls;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views.Edit;

/// <summary>Converters of the Edit area.</summary>
public static class EditConverters
{
    /// <summary>The brush of a section: the operator's own colour when there is one, otherwise the design token.</summary>
    public static FuncValueConverter<SectionPaint?, IBrush?> Paint { get; } = new(paint =>
        paint is null ? null
        : paint.Override is { } own && Color.TryParse(own, out Color colour) ? new SolidColorBrush(colour)
        : Tokens.Brush(paint.Token));
}
