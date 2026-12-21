// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views.Edit;

/// <summary>The song editor of the Edit workspace. The section list and the caret of the lyrics text follow each other.</summary>
public sealed partial class SongEditorView : UserControl
{
    /// <summary>Below this width the section list gives its room to the lyrics and the slides.</summary>
    private const double SectionsMinWidth = 880;

    private SongEditorViewModel? _vm;

    /// <summary>Creates the view.</summary>
    public SongEditorView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach();
        SizeChanged += (_, e) => ApplyWidth(e.NewSize.Width);
        LyricsBox.PropertyChanged += OnLyricsBoxChanged;
    }

    private void Attach()
    {
        if (_vm is not null)
        {
            _vm.CaretRequested -= MoveCaret;
        }

        _vm = DataContext as SongEditorViewModel;
        if (_vm is not null)
        {
            _vm.CaretRequested += MoveCaret;
        }
    }

    private void OnLyricsBoxChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // The section the caret is in is the selected section; only while the operator is in the text.
        if (e.Property == TextBox.CaretIndexProperty && LyricsBox.IsFocused)
        {
            _vm?.SelectSectionAt(LyricsBox.CaretIndex);
        }
    }

    private void MoveCaret(int offset)
    {
        if (!LyricsBox.IsFocused)
        {
            LyricsBox.CaretIndex = Math.Clamp(offset, 0, LyricsBox.Text?.Length ?? 0);
        }
    }

    private void ApplyWidth(double width)
    {
        bool sections = width >= SectionsMinWidth;
        SectionsPanel.IsVisible = sections;
        SectionsLine.IsVisible = sections;
        Root.ColumnDefinitions[0].Width = new GridLength(sections ? 178 : 0);
    }
}
