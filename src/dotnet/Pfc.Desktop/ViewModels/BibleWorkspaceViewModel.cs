// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Desktop.ViewModels;

/// <summary>The Bible workspace (work package UX7). It is built: the tool bar, the menu and Ctrl+3 offer it. Its content is <see cref="BibleViewModel"/>.</summary>
public sealed class BibleWorkspaceViewModel : IWorkspaceViewModel
{
    /// <inheritdoc />
    public WorkspaceKind Kind => WorkspaceKind.Bible;

    /// <inheritdoc />
    public bool IsAvailable => true;
}
