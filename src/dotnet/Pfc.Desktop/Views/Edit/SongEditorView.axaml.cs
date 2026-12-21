// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views.Edit;

/// <summary>The song editor of the Edit workspace. The section list and the caret of the lyrics text follow each other.</summary>
public sealed partial class SongEditorView : UserControl
{
    /// <summary>
    /// Below this width the slides beside the lyrics give their room to the text; the sections on the left, which are small
    /// slides too and hold the buttons to add, move and remove, always stay.
    /// </summary>
    private const double SlidesMinWidth = 880;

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
        bool slides = width >= SlidesMinWidth;
        SlidesPanel.IsVisible = slides;
        SlidesLine.IsVisible = slides;
        Centre.ColumnDefinitions[2].Width = slides ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Root.ColumnDefinitions[4].Width = new GridLength(slides ? 286 : 250);
    }
}
