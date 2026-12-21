// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.Input;

namespace Pfc.Desktop.ViewModels;

/// <summary>Commands of the menu bar and the tool bar that belong to no other area (work package UX1).</summary>
public sealed partial class MainViewModel
{
    /// <summary>Raised when the operator chose Exit; the window closes itself.</summary>
    public event Action? ExitRequested;

    /// <summary>Opens a workspace (tool bar, View menu, Ctrl+1 to Ctrl+3).</summary>
    [RelayCommand]
    private void OpenWorkspace(WorkspaceKind kind) => SelectWorkspace(kind);

    /// <summary>Puts the cursor in the search field (Ctrl+F).</summary>
    [RelayCommand]
    private void Search()
    {
        // The search field is in the source panel: a hidden panel comes back first.
        Prefs.SourcePanelVisible = true;
        Library.FocusSearch();
    }

    /// <summary>Closes the application.</summary>
    [RelayCommand]
    private void Exit() => ExitRequested?.Invoke();
}
