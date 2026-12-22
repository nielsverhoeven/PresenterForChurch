// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Pfc.Desktop.Services;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views.Shell;

/// <summary>
/// The menu bar of the main window (work package UX1). The view only hosts the small form for renaming or deleting the open
/// service, which the menu asks for; everything else is bound to commands.
/// </summary>
public sealed partial class MenuBarView : UserControl
{
    private MainViewModel? _vm;

    /// <summary>Creates the view.</summary>
    public MenuBarView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach();
        ForwardOutputKeys(Bar);
        ForwardOutputKeys(ServicePrompt);
        RenameButton.Click += (_, _) => HidePrompt();
        RenameCancel.Click += (_, _) => HidePrompt();
        DeleteButton.Click += (_, _) => HidePrompt();
        DeleteCancel.Click += (_, _) => HidePrompt();
        if (FlyoutBase.GetAttachedFlyout(Bar) is { } form)
        {
            form.Closed += (_, _) => _vm?.ServicePromptClosed();
        }

        RenameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _vm is not null)
            {
                _vm.Menu.RenameServiceNow.Execute(null);
                HidePrompt();
                e.Handled = true;
            }
        };
    }

    /// <summary>
    /// F1 to F4 must work from anywhere. A menu or a popover can be a window of its own, whose keys do not pass the key handler
    /// of the main window; this passes the four output keys on from there. A key the main window already handled is left alone.
    /// </summary>
    /// <param name="popupContent">What is in the popover.</param>
    /// <param name="owner">A control of the main window, for a popover whose data is not the main window's.</param>
    internal static void ForwardOutputKeys(Control popupContent, Control? owner = null) => popupContent.AddHandler(KeyDownEvent, (sender, e) =>
    {
        if (!e.Handled && e.Key is Key.F1 or Key.F2 or Key.F3 or Key.F4 && (owner is null ? (sender as Control)?.DataContext : TopLevel.GetTopLevel(owner)?.DataContext) is MainViewModel vm)
        {
            KeyAction action = KeyMap.Map(e.Key, e.KeyModifiers, FocusKind.TextInput, vm.PreviewMode);
            if (action.Command != KeyCommand.None)
            {
                vm.Handle(action);
                e.Handled = true;
            }
        }
    });

    private void Attach()
    {
        _vm?.ServicePromptRequested -= ShowPrompt;
        _vm = DataContext as MainViewModel;
        _vm?.ServicePromptRequested += ShowPrompt;
    }

    /// <summary>Shows the form below the menu bar; it is not modal and a click elsewhere closes it.</summary>
    private void ShowPrompt(ServicePromptKind kind)
    {
        RenamePanel.IsVisible = kind == ServicePromptKind.Rename;
        DeletePanel.IsVisible = kind == ServicePromptKind.Delete;
        // After the menu has closed: an open menu would take the focus back.
        Dispatcher.UIThread.Post(() =>
        {
            FlyoutBase.ShowAttachedFlyout(Bar);
            if (kind == ServicePromptKind.Rename)
            {
                RenameBox.Focus();
                RenameBox.SelectAll();
            }
            else
            {
                DeleteCancel.Focus();
            }
        });
    }

    // After the click: a button runs its command after its Click handlers, and a closed form has no command any more.
    private void HidePrompt() => Dispatcher.UIThread.Post(() => FlyoutBase.GetAttachedFlyout(Bar)?.Hide());
}
