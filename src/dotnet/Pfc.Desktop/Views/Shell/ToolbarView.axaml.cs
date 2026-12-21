// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views.Shell;

/// <summary>The tool bar of the main window (work package UX1).</summary>
public sealed partial class ToolbarView : UserControl
{
    /// <summary>Creates the view.</summary>
    public ToolbarView()
    {
        InitializeComponent();
        ThemesButton.Click += (_, _) => OpenThemes();
        foreach (Button button in new[] { AudienceButton, NdiButton, PhonesButton })
        {
            if (button.Flyout is Flyout { Content: Control content })
            {
                MenuBarView.ForwardOutputKeys(content);
            }
        }
    }

    /// <summary>
    /// A button inside a popover was clicked: the popover closes after the click, because a button runs its command after its
    /// Click handlers and a closed popover has no command any more.
    /// </summary>
    private void OnPopoverButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        AudienceButton.Flyout?.Hide();
        NdiButton.Flyout?.Hide();
        PhonesButton.Flyout?.Hide();
    });

    /// <summary>
    /// The Themes button hosts the theme gallery in a popover. Until the gallery is built (work package UX6 switches
    /// <see cref="EditWorkspaceViewModel.IsThemeGalleryAvailable"/> on) the button opens the themes window.
    /// </summary>
    private void OpenThemes()
    {
        if (EditWorkspaceViewModel.IsThemeGalleryAvailable)
        {
            FlyoutBase.ShowAttachedFlyout(ThemesButton);
        }
        else if (DataContext is MainViewModel vm)
        {
            vm.OpenThemesCommand.Execute(null);
        }
    }
}
