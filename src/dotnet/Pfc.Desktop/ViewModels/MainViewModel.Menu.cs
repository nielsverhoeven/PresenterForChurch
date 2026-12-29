// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;
using Pfc.Engine.Client;
using Pfc.Storage;

namespace Pfc.Desktop.ViewModels;

/// <summary>A question of the menu bar about the open service that needs a small form next to the menu.</summary>
public enum ServicePromptKind
{
    /// <summary>Type the new name of the service.</summary>
    Rename,

    /// <summary>Confirm deleting the service.</summary>
    Delete,
}

/// <summary>One entry of a submenu that is built from data (the services to open, the arrangements of a song).</summary>
/// <param name="Title">The text; an underscore in it is shown as typed and is not an access key.</param>
/// <param name="Command">What a click does.</param>
/// <param name="IsChecked">True for the entry that is in use.</param>
public sealed record MenuEntry(string Title, ICommand Command, bool IsChecked)
{
    /// <summary>The title as a menu header: underscores doubled, so that none of them becomes an access key.</summary>
    public string Header => Title.Replace("_", "__", StringComparison.Ordinal);
}

/// <summary>One line of a tool bar popover: a dot and a text.</summary>
/// <param name="Level">The colour of the dot.</param>
/// <param name="Text">The text.</param>
public sealed record StatusLine(StatusLevel Level, string Text);

/// <summary>
/// Commands and state of the menu bar and the tool bar (work package UX1). Every function has one command object: the menu
/// item, the tool bar button and the shortcut (<see cref="CommandFor"/>) all use that object. Commands that belong to another
/// area are passed on unchanged through <see cref="MenuCommands"/>, so the views of the shell bind to this file only.
/// </summary>
public sealed partial class MainViewModel
{
    private MenuCommands? _menu;
    private IReadOnlyList<OutputToolViewModel>? _outputTools;
    private ArrangementEditorViewModel? _menuArrangement;
    private IReadOnlyList<MenuEntry> _serviceMenu = [];
    private long? _menuServiceId;
    private bool _serviceMenuScheduled;
    private IReadOnlyList<MenuEntry> _arrangementMenu = [];

    /// <summary>Raised when the operator chose Exit; the window closes itself.</summary>
    public event Action? ExitRequested;

    /// <summary>Raised when the menu needs the small form for the open service (rename, delete); the menu bar shows it.</summary>
    public event Action<ServicePromptKind>? ServicePromptRequested;

    /// <summary>The commands of the other areas that the menu bar and the tool bar show.</summary>
    public MenuCommands Menu => _menu ??= new MenuCommands(this);

    // ------------------------------------------------------------------ wiring

    partial void OnMenuCreated()
    {
        PropertyChanged += OnMenuSourceChanged;
        Prefs.PropertyChanged += OnMenuSourceChanged;
        Prefs.RouteChanged += OnRoutePrefsChanged;
        ServicePanel.PropertyChanged += OnMenuSourceChanged;
        ServicePanel.Services.CollectionChanged += OnServicesChanged;
        Grid.PropertyChanged += OnMenuSourceChanged;
        Host.Outputs.Changed += OnMenuHostChanged;
        Host.Remote.Changed += OnMenuHostChanged;
        WatchArrangement();
    }

    partial void DisposeMenu()
    {
        PropertyChanged -= OnMenuSourceChanged;
        Prefs.PropertyChanged -= OnMenuSourceChanged;
        Prefs.RouteChanged -= OnRoutePrefsChanged;
        ServicePanel.PropertyChanged -= OnMenuSourceChanged;
        ServicePanel.Services.CollectionChanged -= OnServicesChanged;
        Grid.PropertyChanged -= OnMenuSourceChanged;
        Host.Outputs.Changed -= OnMenuHostChanged;
        Host.Remote.Changed -= OnMenuHostChanged;
        _menuArrangement?.PropertyChanged -= OnArrangementChanged;
        _menuArrangement?.Names.CollectionChanged -= OnArrangementNamesChanged;
    }

    private void OnMenuHostChanged() => _ui.Post(() =>
    {
        if (!_disposed)
        {
            RaiseOutputState();
        }
    });

    // The list is refilled row by row: one rebuild after the last row.
    private void OnServicesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_serviceMenuScheduled)
        {
            return;
        }

        _serviceMenuScheduled = true;
        _ui.Post(() =>
        {
            _serviceMenuScheduled = false;
            if (!_disposed)
            {
                RebuildServiceMenu();
            }
        });
    }

    private void OnArrangementChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ArrangementEditorViewModel.SelectedArrangement))
        {
            RebuildArrangementMenu();
        }
    }

    private void OnArrangementNamesChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildArrangementMenu();

    private void OnMenuSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (ReferenceEquals(sender, this))
        {
            switch (e.PropertyName)
            {
                case nameof(State):
                    OnPropertyChanged(nameof(CanEditSelectedSong));
                    OnPropertyChanged(nameof(EditSongHint));
                    OnPropertyChanged(nameof(ServiceHint));
                    if (Workspace.Current?.Id != _menuServiceId)
                    {
                        RebuildServiceMenu();
                    }

                    break;
                case nameof(PreviewMode):
                    OnPropertyChanged(nameof(TakeHint));
                    break;
            }
        }
        else if (ReferenceEquals(sender, Prefs))
        {
            switch (e.PropertyName)
            {
                case nameof(UiPreferences.SlideView):
                    OnPropertyChanged(nameof(IsGridView));
                    OnPropertyChanged(nameof(IsTextView));
                    OnPropertyChanged(nameof(IsListView));
                    break;
                case nameof(UiPreferences.TileWidth):
                    OnPropertyChanged(nameof(CanLargerSlides));
                    OnPropertyChanged(nameof(CanSmallerSlides));
                    OnPropertyChanged(nameof(LargerSlidesHint));
                    OnPropertyChanged(nameof(SmallerSlidesHint));
                    break;
            }
        }
        else if (ReferenceEquals(sender, ServicePanel) && e.PropertyName == nameof(ServicePanelViewModel.SelectedRow))
        {
            OnPropertyChanged(nameof(HasSelectedItem));
            OnPropertyChanged(nameof(ItemHint));
        }
        else if (ReferenceEquals(sender, Grid) && e.PropertyName == nameof(SlideGridViewModel.Arrangement))
        {
            WatchArrangement();
        }
    }

    private void WatchArrangement()
    {
        _menuArrangement?.PropertyChanged -= OnArrangementChanged;
        _menuArrangement?.Names.CollectionChanged -= OnArrangementNamesChanged;
        _menuArrangement = Grid.Arrangement;
        _menuArrangement?.PropertyChanged += OnArrangementChanged;
        _menuArrangement?.Names.CollectionChanged += OnArrangementNamesChanged;
        RebuildArrangementMenu();
        OnPropertyChanged(nameof(HasArrangements));
        OnPropertyChanged(nameof(ArrangementHint));
    }

    // ------------------------------------------------------------------ what is possible now, and why not

    /// <summary>True when an item of the service is selected.</summary>
    public bool HasSelectedItem => ServicePanel.SelectedRow is not null;

    /// <summary>Why the item commands are off, or null.</summary>
    public string? ItemHint => HasSelectedItem ? null : Loc.Get("Shell.Why.NoItem");

    /// <summary>Why the service commands are off, or null.</summary>
    public string? ServiceHint => HasService ? null : Loc.Get("Shell.Why.NoService");

    /// <summary>True when the selected item is a song of the library.</summary>
    public bool CanEditSelectedSong =>
        State.SelectedItemId is { } id && (Workspace.Current?.Items.OfType<SongItem>().Any(i => i.Id == id) ?? false);

    /// <summary>Why "Edit this song" is off, or null.</summary>
    public string? EditSongHint => CanEditSelectedSong ? null : Loc.Get("Shell.Why.NoSong");

    /// <summary>True when the selected item is a song, which has arrangements to choose from.</summary>
    public bool HasArrangements => Grid.Arrangement is not null;

    /// <summary>Why "Arrangement" is off, or null.</summary>
    public string? ArrangementHint => HasArrangements ? null : Loc.Get("Shell.Why.NoSong");

    /// <summary>Why "Take" is off, or null.</summary>
    public string? TakeHint => PreviewMode ? null : Loc.Get("Shell.Why.NoPreviewMode");

    /// <summary>True while the slides are shown as a grid.</summary>
    public bool IsGridView => SlideViews.Normalize(Prefs.SlideView) == SlideViews.Grid;

    /// <summary>True while the slides are shown as text.</summary>
    public bool IsTextView => SlideViews.Normalize(Prefs.SlideView) == SlideViews.Text;

    /// <summary>True while the slides are shown as a list.</summary>
    public bool IsListView => SlideViews.Normalize(Prefs.SlideView) == SlideViews.List;

    /// <summary>True when the slides can be shown larger.</summary>
    public bool CanLargerSlides => Prefs.TileWidth < UiPreferences.MaxTileWidth;

    /// <summary>True when the slides can be shown smaller.</summary>
    public bool CanSmallerSlides => Prefs.TileWidth > UiPreferences.MinTileWidth;

    /// <summary>Why "Larger slides" is off, or null.</summary>
    public string? LargerSlidesHint => CanLargerSlides ? null : Loc.Get("Shell.Why.Largest");

    /// <summary>Why "Smaller slides" is off, or null.</summary>
    public string? SmallerSlidesHint => CanSmallerSlides ? null : Loc.Get("Shell.Why.Smallest");

    /// <summary>The services of "Open service", newest first, the open one checked.</summary>
    public IReadOnlyList<MenuEntry> ServiceMenu => _serviceMenu;

    /// <summary>The arrangements of the selected song, the one in use checked.</summary>
    public IReadOnlyList<MenuEntry> ArrangementMenu => _arrangementMenu;

    private void RebuildServiceMenu()
    {
        long? open = _menuServiceId = Workspace.Current?.Id;
        _serviceMenu = [.. ServicePanel.Services.Select(s => new MenuEntry(s.Name, new RelayCommand(() => _ = ServicePanel.OpenAsync(s.Id)), s.Id == open))];
        OnPropertyChanged(nameof(ServiceMenu));
    }

    private void RebuildArrangementMenu()
    {
        ArrangementEditorViewModel? editor = Grid.Arrangement;
        _arrangementMenu = editor is null
            ? []
            : [.. editor.Names.Select(n => new MenuEntry(n, new RelayCommand(() => editor.SelectArrangementCommand.Execute(n)), n == editor.SelectedArrangement))];
        OnPropertyChanged(nameof(ArrangementMenu));
    }

    // ------------------------------------------------------------------ outputs and phones (tool bar)

    /// <summary>The three outputs, in their fixed order: what each does on its screen and over NDI, and its switches.</summary>
    public IReadOnlyList<OutputToolViewModel> OutputTools =>
        _outputTools ??= [.. new[] { OutputProfile.Audience, OutputProfile.Stream, OutputProfile.Stage }.Select(o => new OutputToolViewModel(this, o, _ui))];

    /// <summary>The audience output.</summary>
    public OutputToolViewModel AudienceOutput => OutputTools[0];

    /// <summary>The stream output.</summary>
    public OutputToolViewModel StreamOutput => OutputTools[1];

    /// <summary>The stage output.</summary>
    public OutputToolViewModel StageOutput => OutputTools[2];

    /// <summary>The phones that are connected now, for the Phones popover.</summary>
    public IReadOnlyList<StatusLine> PhoneLines =>
        [.. Host.Remote.ConnectedClients.Select(c => new StatusLine(StatusLevel.Green, c.Name))];

    private void OnRoutePrefsChanged(RoutePreferences route, string property) => RaiseOutputState();

    private void RaiseOutputState()
    {
        // All three: a monitor that one output takes or releases changes what another can do.
        foreach (OutputToolViewModel output in OutputTools)
        {
            output.Raise();
        }

        OnPropertyChanged(nameof(PhoneLines));
    }

    // ------------------------------------------------------------------ commands of the shell

    /// <summary>Opens a workspace (tool bar, View menu, Ctrl+1 to Ctrl+3).</summary>
    [RelayCommand]
    private void OpenWorkspace(WorkspaceKind kind) => SelectWorkspace(kind);

    /// <summary>Puts the cursor in the search field (Ctrl+F).</summary>
    [RelayCommand]
    private void Search()
    {
        // The search field is in the source panel: a hidden panel comes back first.
        Prefs.SourcePanelVisible = true;
        Library.FocusSearch();
    }

    /// <summary>Closes the application.</summary>
    [RelayCommand]
    private void Exit() => ExitRequested?.Invoke();

    /// <summary>Selects the next item of the service without putting it live (arrow down).</summary>
    [RelayCommand]
    private void NextItem() => SelectItemOffset(1);

    /// <summary>Selects the previous item of the service without putting it live (arrow up).</summary>
    [RelayCommand]
    private void PreviousItem() => SelectItemOffset(-1);

    /// <summary>Opens the input for a name and role (Ctrl+L).</summary>
    [RelayCommand]
    private void NameAndRole() => OpenPrompt(PromptKind.LowerThird);

    /// <summary>Opens the input for a stage message (Ctrl+M).</summary>
    [RelayCommand]
    private void StageMessage() => OpenPrompt(PromptKind.StageMessage);

    /// <summary>Switches preview mode on or off.</summary>
    [RelayCommand]
    private void TogglePreviewMode() => Prefs.PreviewMode = !Prefs.PreviewMode;

    /// <summary>Switches "stop at the end of an item" on or off.</summary>
    [RelayCommand]
    private void ToggleStopAtEnd() => Prefs.StopAtEndOfItem = !Prefs.StopAtEndOfItem;

    /// <summary>Shows or hides the source panel.</summary>
    [RelayCommand]
    private void ToggleSourcePanel() => Prefs.SourcePanelVisible = !Prefs.SourcePanelVisible;

    /// <summary>Shows or hides the Live column.</summary>
    [RelayCommand]
    private void ToggleLiveColumn() => Prefs.LiveColumnVisible = !Prefs.LiveColumnVisible;

    /// <summary>Asks for the new name of the open service in a small form next to the menu.</summary>
    [RelayCommand]
    private void RenameService()
    {
        // The service panel leaves a typed name alone while this is set.
        ServicePanel.IsPickerOpen = true;
        ServicePanel.NameEdit = ServicePanel.ServiceName;
        ServicePromptRequested?.Invoke(ServicePromptKind.Rename);
    }

    /// <summary>The form of the menu closed, by an answer or without one: a name that was typed and not used is forgotten.</summary>
    public void ServicePromptClosed()
    {
        ServicePanel.IsPickerOpen = false;
        ServicePanel.NameEdit = ServicePanel.ServiceName;
    }

    /// <summary>Asks to confirm deleting the open service in a small form next to the menu.</summary>
    [RelayCommand]
    private void DeleteService() => ServicePromptRequested?.Invoke(ServicePromptKind.Delete);

    /// <summary>Deletes the open service: the answer "Delete" of the form. The service panel's own command does the work.</summary>
    [RelayCommand]
    private void ConfirmDeleteService()
    {
        ServicePanel.ConfirmingDelete = true;
        ServicePanel.DeleteServiceCommand.Execute(null);
    }

    /// <summary>Brings the place forward where a text item is typed (the Text tab of the library).</summary>
    [RelayCommand]
    private void NewTextItem()
    {
        Prefs.SourcePanelVisible = true;
        SelectWorkspace(WorkspaceKind.Show);
        Library.SelectedTab = 2;
    }

    /// <summary>Opens the import of songs, services and Bibles.</summary>
    [RelayCommand]
    private Task OpenImportAsync() => OpenSettings(SettingsPage.Import);

    /// <summary>Opens the place where the usage report is exported.</summary>
    [RelayCommand]
    private Task OpenUsageReportAsync() => OpenSettings(SettingsPage.Ccli);

    /// <summary>Opens the list of shortcuts.</summary>
    [RelayCommand]
    private void OpenShortcuts() => _screens.Show(new ShortcutsViewModel(EditWorkspace.IsAvailable, BibleWorkspace.IsAvailable), Loc.Get("Shell.Shortcuts.Title"));

    /// <summary>Opens the About screen.</summary>
    [RelayCommand]
    private void OpenAbout() => _screens.Show(new AboutViewModel(), Loc.Get("Shell.About.Title"));

    /// <summary>Opens the folder with the log files in the file manager.</summary>
    [RelayCommand]
    private void OpenLogFolder()
    {
        if (!AppLog.OpenFolder())
        {
            ErrorMessage = Loc.Format("Settings.LogFolderFailed", AppLog.Directory);
        }
    }

    /// <summary>
    /// The command object behind a shortcut, with its parameter: the same object the menu item and the tool bar button use.
    /// Null for a key that is no command of its own (a section jump carries the section in the key).
    /// </summary>
    public (ICommand Command, object? Parameter)? CommandFor(KeyCommand key) => key switch
    {
        KeyCommand.Next => (NextCommand, null),
        KeyCommand.Previous => (PreviousCommand, null),
        KeyCommand.NextItem => (NextItemCommand, null),
        KeyCommand.PreviousItem => (PreviousItemCommand, null),
        KeyCommand.Blank => (BlankCommand, null),
        KeyCommand.Logo => (LogoCommand, null),
        KeyCommand.ClearText => (ClearTextCommand, null),
        KeyCommand.ClearAll => (ClearAllCommand, null),
        KeyCommand.FocusSearch => (SearchCommand, null),
        KeyCommand.LowerThirdInput => (NameAndRoleCommand, null),
        KeyCommand.StageMessageInput => (StageMessageCommand, null),
        KeyCommand.Take => (TakeCommand, null),
        KeyCommand.NewService => (Menu.NewService, null),
        KeyCommand.EditSong => (Menu.EditSong, null),
        KeyCommand.OpenSettings => (OpenSettingsCommand, null),
        KeyCommand.WorkspaceShow => (OpenWorkspaceCommand, WorkspaceKind.Show),
        KeyCommand.WorkspaceEdit => (OpenWorkspaceCommand, WorkspaceKind.Edit),
        KeyCommand.WorkspaceBible => (OpenWorkspaceCommand, WorkspaceKind.Bible),
        _ => null,
    };
}

/// <summary>
/// The commands of the other areas that the menu bar and the tool bar show, passed on unchanged. When an area renames one of
/// its commands, this is the only place of the shell that has to follow.
/// </summary>
public sealed class MenuCommands
{
    private readonly MainViewModel _main;

    /// <summary>Creates the list for a main window.</summary>
    public MenuCommands(MainViewModel main) => _main = main;

    /// <summary>New service (Ctrl+N).</summary>
    public ICommand NewService => _main.ServicePanel.NewServiceCommand;

    /// <summary>Renames the open service to the typed name.</summary>
    public ICommand RenameServiceNow => _main.ServicePanel.RenameServiceCommand;

    /// <summary>New song.</summary>
    public ICommand NewSong => _main.Library.NewSongCommand;

    /// <summary>Edit the song of the selected item (Ctrl+E).</summary>
    public ICommand EditSong => _main.EditSelectedSongCommand;

    /// <summary>Move the selected item up (Alt+Up in the service list).</summary>
    public ICommand MoveItemUp => _main.ServicePanel.MoveUpCommand;

    /// <summary>Move the selected item down (Alt+Down in the service list).</summary>
    public ICommand MoveItemDown => _main.ServicePanel.MoveDownCommand;

    /// <summary>Remove the selected item (Delete in the service list).</summary>
    public ICommand RemoveItem => _main.ServicePanel.RemoveSelectedCommand;

    /// <summary>Show the slides as a grid, as text or as a list; the parameter is a value of <see cref="SlideViews"/>.</summary>
    public ICommand SetSlideView => _main.Grid.SetSlideViewCommand;

    /// <summary>Larger slides.</summary>
    public ICommand LargerSlides => _main.Grid.LargerSlidesCommand;

    /// <summary>Smaller slides.</summary>
    public ICommand SmallerSlides => _main.Grid.SmallerSlidesCommand;

    /// <summary>Show or hide the arrangement bar.</summary>
    public ICommand ToggleArrangementBar => _main.Grid.ToggleArrangementBarCommand;

    /// <summary>The themes.</summary>
    public ICommand Themes => _main.OpenThemesCommand;

    /// <summary>The import from SongSelect.</summary>
    public ICommand SongSelect => _main.OpenSongSelectCommand;

    /// <summary>Restart the engine.</summary>
    public ICommand RestartEngine => _main.Status.RestartEngineCommand;
}
