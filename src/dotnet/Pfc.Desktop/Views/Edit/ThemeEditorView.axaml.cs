// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;

namespace Pfc.Desktop.Views.Edit;

/// <summary>The theme editor of the Edit workspace.</summary>
public sealed partial class ThemeEditorView : UserControl
{
    /// <summary>Below this width the list of themes gives its room to the preview.</summary>
    private const double ListMinWidth = 880;

    /// <summary>Creates the view.</summary>
    public ThemeEditorView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            bool list = e.NewSize.Width >= ListMinWidth;
            ListPanel.IsVisible = list;
            ListLine.IsVisible = list;
            Root.ColumnDefinitions[0].Width = new GridLength(list ? 178 : 0);
        };
    }
}
