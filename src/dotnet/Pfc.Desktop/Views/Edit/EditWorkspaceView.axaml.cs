// SPDX-License-Identifier: GPL-3.0-only
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views.Edit;

/// <summary>The Edit workspace: the song editor and the theme editor inside the main window.</summary>
public sealed partial class EditWorkspaceView : UserControl
{
    private EditWorkspaceViewModel? _workspace;

    /// <summary>Creates the view.</summary>
    public EditWorkspaceView()
    {
        InitializeComponent();
        KeyDown += OnKeyDown;
        DataContextChanged += (_, _) => Attach();
    }

    private void Attach()
    {
        if (_workspace is not null)
        {
            _workspace.Presented -= TakeFocus;
        }

        _workspace = (DataContext as MainViewModel)?.EditWorkspace;
        if (_workspace is not null)
        {
            _workspace.Presented += TakeFocus;
        }
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && IsVisible)
        {
            TakeFocus();
        }
    }

    /// <summary>
    /// The focus moves into the workspace when it opens and each time something is opened in it. Otherwise it would stay in the
    /// service list or the tool bar, where Space and the arrows page the live slide, and Ctrl+S would not save. The focus goes to
    /// the section list and not into the text: a key meant for the slides must not change the lyrics either.
    /// </summary>
    private void TakeFocus() => Dispatcher.UIThread.Post(
        () =>
        {
            if (!IsEffectivelyVisible || IsKeyboardFocusWithin || DataContext is not MainViewModel { EditWorkspace: { } workspace })
            {
                return;
            }

            ListBox? sections = workspace.ShowSong
                ? this.GetVisualDescendants().OfType<ListBox>().FirstOrDefault(l => l.Name == "SectionList")
                : null;
            Control? section = sections?.ContainerFromIndex(Math.Max(0, sections.SelectedIndex));
            if (section?.Focus() != true)
            {
                (workspace.IsThemesMode ? ThemesMode : SongMode).Focus();
            }
        },
        DispatcherPriority.Background);

    /// <summary>Ctrl+S saves the open song or theme. It only acts while the focus is inside this workspace.</summary>
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta;
        if (e.Handled || !ctrl || e.Key != Key.S || DataContext is not MainViewModel { EditWorkspace: { } workspace })
        {
            return;
        }

        ICommand? save = workspace.ShowSong ? workspace.SaveSongCommand
            : workspace.IsThemesMode ? workspace.Themes?.SaveCommand
            : null;
        if (save is null)
        {
            return;
        }

        if (save.CanExecute(null))
        {
            save.Execute(null);
        }

        e.Handled = true;
    }
}
