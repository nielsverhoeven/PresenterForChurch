// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Desktop.ViewModels;

/// <summary>The Edit workspace (work package UX6). A placeholder until that package builds it.</summary>
public sealed class EditWorkspaceViewModel : IWorkspaceViewModel
{
    /// <inheritdoc />
    public WorkspaceKind Kind => WorkspaceKind.Edit;

    /// <inheritdoc />
    public bool IsAvailable => false;

    /// <summary>
    /// A constant: true once the theme gallery (<c>Views/Edit/ThemeGalleryView</c>) is built. Until then the Themes button of the
    /// tool bar opens the themes window instead of the popover.
    /// </summary>
    public static bool IsThemeGalleryAvailable => false;
}
