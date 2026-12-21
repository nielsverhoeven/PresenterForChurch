// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Desktop.ViewModels;

/// <summary>The source panel: services, library and the contents of the chosen source (work package UX2).</summary>
public sealed partial class MainViewModel
{
    /// <summary>The source panel. It is made on first use, on top of <see cref="ServicePanel"/> and <see cref="Library"/>.</summary>
    public SourcesViewModel Sources => field ??= new SourcesViewModel(ServicePanel, Library, Prefs);
}
