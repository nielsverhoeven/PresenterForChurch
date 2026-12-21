// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;

namespace Pfc.Desktop.Views.Live;

/// <summary>The strip that replaces the Live column in a narrow window (work package UX4).</summary>
public sealed partial class LiveStripView : UserControl
{
    /// <summary>Creates the view.</summary>
    public LiveStripView()
    {
        InitializeComponent();
        QuickInputFocus.Attach(this, PromptText, PromptRole);
    }
}
