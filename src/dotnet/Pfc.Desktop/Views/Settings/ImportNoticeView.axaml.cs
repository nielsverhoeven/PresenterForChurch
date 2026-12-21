// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;

namespace Pfc.Desktop.Views.Settings;

/// <summary>The strip in the main window with the result of an import that ended while the settings window was closed.</summary>
public sealed partial class ImportNoticeView : UserControl
{
    /// <summary>Creates the view.</summary>
    public ImportNoticeView() => InitializeComponent();
}
