// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Desktop.ViewModels;

/// <summary>The Bible workspace (work package UX7). A placeholder until that package builds it.</summary>
public sealed class BibleWorkspaceViewModel : IWorkspaceViewModel
{
    /// <inheritdoc />
    public WorkspaceKind Kind => WorkspaceKind.Bible;

    /// <inheritdoc />
    public bool IsAvailable => false;
}
