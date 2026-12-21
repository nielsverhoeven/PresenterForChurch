// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Input;
using Pfc.Desktop.ViewModels;
using Pfc.Storage;

namespace Pfc.Desktop.Views.Sources;

/// <summary>The source panel of the main window: the open service and the library (work package UX2).</summary>
public sealed partial class SourcesView : UserControl
{
    private MainViewModel? _vm;

    /// <summary>Creates the view.</summary>
    public SourcesView()
    {
        InitializeComponent();
        ServiceList.KeyDown += OnServiceListKeyDown;
        SongList.DoubleTapped += (_, _) => AddSelectedSong();
        SongList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                AddSelectedSong();
                e.Handled = true;
            }
        };
        SearchBox.KeyDown += OnSearchKeyDown;
        DataContextChanged += (_, _) => Attach();
    }

    private void Attach()
    {
        if (_vm is not null)
        {
            _vm.Library.SearchFocusRequested -= FocusSearch;
        }

        _vm = DataContext as MainViewModel;
        if (_vm is not null)
        {
            _vm.Library.SearchFocusRequested += FocusSearch;
        }
    }

    private void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnServiceListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None)
        {
            _vm.ServicePanel.RemoveSelectedCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Up)
        {
            _vm.ServicePanel.MoveUpCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Down)
        {
            _vm.ServicePanel.MoveDownCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _vm.ServicePanel.SelectedRow is { } row)
        {
            // Enter selects the item in the grid without putting anything live.
            _vm.Execute(new Pfc.Show.ItemSelect(row.ItemId));
            e.Handled = true;
        }
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        LibraryViewModel lib = _vm.Library;
        if (e.Key is Key.Down or Key.Up && lib.Songs.Count > 0)
        {
            int i = lib.SelectedSong is { } s ? lib.Songs.IndexOf(s) : -1;
            lib.SelectedSong = lib.Songs[Math.Clamp(i + (e.Key == Key.Down ? 1 : -1), 0, lib.Songs.Count - 1)];
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            AddSelectedSong();
            e.Handled = true;
        }
    }

    private void AddSelectedSong() => _vm?.Library.AddSongCommand.Execute(null);

    internal void OnServicePicked(object? sender, SelectionChangedEventArgs e)
    {
        if (_vm is not null && e.AddedItems.Count > 0 && e.AddedItems[0] is ServiceSummary summary)
        {
            _ = _vm.ServicePanel.OpenAsync(summary.Id);
            ServiceButton.Flyout?.Hide();
        }
    }
}
