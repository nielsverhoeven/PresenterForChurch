// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;

namespace Pfc.Desktop.Views.Edit;

/// <summary>The theme editor of the Edit workspace.</summary>
public sealed partial class ThemeEditorView : UserControl
{
    /// <summary>Below this width the form is narrower, so that the preview keeps some room.</summary>
    private const double CompactWidth = 880;

    /// <summary>Creates the view.</summary>
    public ThemeEditorView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => Root.ColumnDefinitions[4].Width = new GridLength(e.NewSize.Width >= CompactWidth ? 300 : 260);
    }
}
