// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Desktop.ViewModels;

/// <summary>The Bible workspace (work package UX7).</summary>
public sealed partial class MainViewModel
{
    /// <summary>The Bible workspace.</summary>
    public BibleWorkspaceViewModel BibleWorkspace { get; } = new();
}
