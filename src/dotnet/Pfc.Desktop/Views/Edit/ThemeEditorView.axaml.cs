// SPDX-License-Identifier: GPL-3.0-only
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Pfc.Desktop.ViewModels;
using Pfc.Desktop.Views.Shell;
using Pfc.Domain;

namespace Pfc.Desktop.Views.Edit;

/// <summary>The theme editor of the Edit workspace.</summary>
public sealed partial class ThemeEditorView : UserControl
{
    /// <summary>Below this width the side panels are narrower, so that the slide keeps some room.</summary>
    private const double CompactWidth = 880;

    /// <summary>Creates the view.</summary>
    public ThemeEditorView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            bool wide = e.NewSize.Width >= CompactWidth;
            Root.ColumnDefinitions[0].Width = new GridLength(wide ? 190 : 164);
            Root.ColumnDefinitions[4].Width = new GridLength(wide ? 300 : 260);
        };
        KeyDown += OnKeyDown;
        LostFocus += (_, _) => Dispatcher.UIThread.Post(KeepFocus, DispatcherPriority.Background);
        MenuBarView.ForwardOutputKeys(TemplateList, this);
        MenuBarView.ForwardOutputKeys(AddList, this);
    }

    /// <summary>
    /// A button that is disabled or hidden by its own click, or a list row that is replaced, takes the focus with it. The slide gets
    /// it then, so that the arrow keys go on moving the block.
    /// </summary>
    private void KeepFocus()
    {
        if (IsEffectivelyVisible && TopLevel.GetTopLevel(this) is { FocusManager: { } focus } && focus.GetFocusedElement() is null)
        {
            Canvas.Focus();
        }
    }

    private ThemesViewModel? Editor => DataContext as ThemesViewModel;

    private void OnTemplateChosen(object? sender, RoutedEventArgs e)
    {
        NewThemeButton.Flyout?.Hide();
        if (sender is Control { Tag: ThemeTemplateViewModel template })
        {
            Editor?.NewThemeCommand.Execute(template);
        }
    }

    private void OnAddBlock(object? sender, RoutedEventArgs e)
    {
        AddBlockButton.Flyout?.Hide();
        if (sender is Control { Tag: ThemeBlockContent content })
        {
            Editor?.AddBlockCommand.Execute(content);
            Canvas.Focus();
        }
    }

    /// <summary>
    /// The keys of the editor. A text field keeps its own Ctrl+Z, Ctrl+Y and Delete; Delete and Ctrl+D belong to the canvas and the
    /// list of blocks, so that they never touch a block while another control has the focus.
    /// </summary>
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Source is TextBox || Editor is not { } editor)
        {
            return;
        }

        bool ctrl = e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta;
        bool ctrlShift = e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift);
        bool onBlocks = Canvas.IsFocused || BlockList.IsKeyboardFocusWithin;
        ICommand? command = e.Key switch
        {
            Key.Z when ctrl => editor.UndoCommand,
            Key.Y when ctrl => editor.RedoCommand,
            Key.Z when ctrlShift => editor.RedoCommand,
            Key.D when ctrl && onBlocks => editor.DuplicateBlockCommand,
            Key.Delete when e.KeyModifiers == KeyModifiers.None && onBlocks => editor.DeleteBlockCommand,
            _ => null,
        };
        if (command is null)
        {
            return;
        }

        if (command.CanExecute(null))
        {
            command.Execute(null);
        }

        e.Handled = true;
    }
}
