// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Input;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views.Edit;

/// <summary>The Edit workspace: the song editor and the theme editor inside the main window.</summary>
public sealed partial class EditWorkspaceView : UserControl
{
    /// <summary>Creates the view.</summary>
    public EditWorkspaceView()
    {
        InitializeComponent();
        KeyDown += OnKeyDown;
    }

    /// <summary>Ctrl+S saves the open song. It only acts while the focus is inside this workspace.</summary>
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta;
        if (!e.Handled && ctrl && e.Key == Key.S && DataContext is MainViewModel { EditWorkspace: { ShowSong: true } workspace })
        {
            if (workspace.SaveSongCommand.CanExecute(null))
            {
                workspace.SaveSongCommand.Execute(null);
            }

            e.Handled = true;
        }
    }
}
