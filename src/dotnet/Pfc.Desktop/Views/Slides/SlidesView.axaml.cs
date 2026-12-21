// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views.Slides;

/// <summary>The Show workspace: title strip, arrangement and slide grid (work package UX3).</summary>
public sealed partial class SlidesView : UserControl
{
    private MainViewModel? _vm;

    /// <summary>Creates the view.</summary>
    public SlidesView()
    {
        InitializeComponent();
        SizeS.Click += (_, _) => SetGridSize("S");
        SizeM.Click += (_, _) => SetGridSize("M");
        SizeL.Click += (_, _) => SetGridSize("L");
        DataContextChanged += (_, _) => Attach();
    }

    private void Attach()
    {
        if (_vm is not null)
        {
            _vm.Prefs.PropertyChanged -= OnPrefsChanged;
        }

        _vm = DataContext as MainViewModel;
        if (_vm is not null)
        {
            _vm.Prefs.PropertyChanged += OnPrefsChanged;
        }

        UpdateSizeButtons();
    }

    private void OnPrefsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UiPreferences.GridSize))
        {
            UpdateSizeButtons();
        }
    }

    private void UpdateSizeButtons()
    {
        string size = _vm?.Prefs.GridSize ?? "M";
        SizeS.IsChecked = size == "S";
        SizeM.IsChecked = size == "M";
        SizeL.IsChecked = size == "L";
    }

    private void SetGridSize(string size)
    {
        if (_vm is not null)
        {
            _vm.Prefs.GridSize = size;
        }

        UpdateSizeButtons();
    }
}
