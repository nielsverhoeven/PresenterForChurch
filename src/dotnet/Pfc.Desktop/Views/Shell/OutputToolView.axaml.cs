// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views.Shell;

/// <summary>One of the three outputs in the tool bar: a button with a state dot, and a popover with its screen and its NDI source.</summary>
public sealed partial class OutputToolView : UserControl
{
    /// <summary>Creates the view.</summary>
    public OutputToolView()
    {
        InitializeComponent();
        if ((ToolButton.Flyout as Flyout)?.Content is Control content)
        {
            MenuBarView.ForwardOutputKeys(content, this);
        }

        SettingsButton.Click += (_, _) => (TopLevel.GetTopLevel(this)?.DataContext as MainViewModel)?.OpenOutputsCommand.Execute(null);
    }

    /// <summary>The icon of the button.</summary>
    public Geometry? Icon
    {
        get => ToolIcon.Data;
        set => ToolIcon.Data = value;
    }

    // The popover closes after the click: a button runs its command after its Click handlers, and a closed popover has no
    // command any more.
    private void OnPopoverButtonClick(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(() => ToolButton.Flyout?.Hide());
}
