// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;

namespace Pfc.Desktop.Views.Live;

/// <summary>The tabs with the quick inputs below the live picture (work package UX4).</summary>
public sealed partial class LiveInputsView : UserControl
{
    /// <summary>Creates the view.</summary>
    public LiveInputsView()
    {
        InitializeComponent();
        QuickInputFocus.Attach(this, PromptText, PromptRole);
    }
}
