// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views.Edit;

/// <summary>The theme gallery in the popover of the Themes button.</summary>
public sealed partial class ThemeGalleryView : UserControl
{
    /// <summary>Creates the view.</summary>
    public ThemeGalleryView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Refresh();
        // "Edit themes" leaves for the workspace: the popover has done its work.
        // Closed after the click was handled: the button reads its command, through the popover, after raising Click.
        EditThemesButton.Click += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => this.GetLogicalAncestors().OfType<Popup>().FirstOrDefault()?.Close());
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Refresh();
    }

    /// <summary>Each time the popover opens the gallery shows the themes as they are now.</summary>
    private void Refresh() => (DataContext as MainViewModel)?.EditWorkspace.Gallery.Refresh();
}
