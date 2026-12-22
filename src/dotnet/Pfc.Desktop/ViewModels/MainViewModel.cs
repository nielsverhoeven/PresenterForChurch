// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Show;

namespace Pfc.Desktop.ViewModels;

/// <summary>
/// The main window. Every live action goes through <see cref="ShowController.Execute"/> with <see cref="CommandOrigin.Operator"/> (G-6);
/// everything shown is rendered from <see cref="ShowState"/>, which is marshalled to the UI thread and coalesced.
/// <para>
/// The class is cut into partial files, one per area of the window, so that the areas can be worked on at the same time:
/// this file (construction, state rendering, workspaces, shortcuts, errors), <c>.Live</c> (output buttons, paging, prompt, pairing
/// banner), <c>.Screens</c> (settings, outputs, phones), <c>.Menu</c> (menu and tool bar commands), <c>.Edit</c> (song editor,
/// themes) and <c>.Bible</c>. An area hooks into the constructor, the state rendering and the disposal through the partial
/// methods <c>On…Created</c>, <c>Render…</c> and <c>Dispose…</c> of its own file.
/// </para>
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IUiDispatcher _ui;
    private readonly IScreenService _screens;
    private readonly IFilePicker _picker;
    private readonly TimeProvider _time;
    private ShowState _latest;
    private int _scheduled;
    private bool _disposed;

    [ObservableProperty]
    private ShowState _state;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLiveColumn))]
    private bool _isNarrow;

    [ObservableProperty]
    private string? _errorMessage;

    private WorkspaceKind _currentWorkspace = WorkspaceKind.Show;

    /// <summary>Creates the main view model. Call <see cref="InitializeAsync"/> next.</summary>
    public MainViewModel(IAppHost host, UiPreferences prefs, IUiDispatcher ui, IScreenService screens, IFilePicker picker, TimeProvider? time = null)
    {
        Host = host;
        Prefs = prefs;
        _ui = ui;
        _screens = screens;
        _picker = picker;
        _time = time ?? TimeProvider.System;
        Themes = new ThemeCache();
        Workspace = new ServiceWorkspace(host.Library, host.Show);
        ServicePanel = new ServicePanelViewModel(Workspace, host.Show, ui, ReportError);
        Library = new LibraryViewModel(host.Library, Workspace, picker, ui, ReportError);
        CentralSync = new CentralSyncViewModel(host.Sync, ui);
        Grid = new SlideGridViewModel(host.Show, Themes, prefs, Workspace, host.Library, ui, ReportError);
        Live = new LivePanelViewModel(host.Preview, _time);
        Status = new StatusBarViewModel(host.Outputs, host.Remote, prefs, host.Outputs.RestartEngine);
        _latest = _state = host.Show.State;

        Host.Show.StateChanged += HandleShowStateChanged;
        Host.Outputs.Changed += OnHostChanged;
        Host.Remote.Changed += OnHostChanged;
        Host.Sync.LibraryChanged += OnLibrarySynced;
        Host.Sync.LoadedServiceChanged += OnLoadedServiceSynced;
        Workspace.SavedAsCopy += ReportSavedAsCopy;
        Workspace.ServicesChanged += () => _ = ServicePanel.RefreshServicesAsync();
        Prefs.PropertyChanged += OnPrefsChanged;
        OnLiveCreated();
        OnScreensCreated();
        OnMenuCreated();
        OnEditCreated();
        OnBibleCreated();
        Render(_state);
    }

    /// <summary>The host (engine, server, library, controller).</summary>
    public IAppHost Host { get; }

    /// <summary>The operator preferences.</summary>
    public UiPreferences Prefs { get; }

    /// <summary>The themes in memory.</summary>
    public ThemeCache Themes { get; }

    /// <summary>The open service.</summary>
    public ServiceWorkspace Workspace { get; }

    /// <summary>The "Central library" settings.</summary>
    public CentralSyncViewModel CentralSync { get; }

    /// <summary>The SERVICE panel.</summary>
    public ServicePanelViewModel ServicePanel { get; }

    /// <summary>The LIBRARY panel.</summary>
    public LibraryViewModel Library { get; }

    /// <summary>The slide grid.</summary>
    public SlideGridViewModel Grid { get; }

    /// <summary>The LIVE panel.</summary>
    public LivePanelViewModel Live { get; }

    /// <summary>The status bar.</summary>
    public StatusBarViewModel Status { get; }

    /// <summary>The controller.</summary>
    public ShowController Show => Host.Show;

    /// <summary>True when preview mode is on (a fourth column "Preview" and a Take button).</summary>
    public bool PreviewMode => Prefs.PreviewMode;

    /// <summary>True when a service is open.</summary>
    public bool HasService => State.Service is not null;

    // ------------------------------------------------------------------ workspaces and panels

    /// <summary>The workspace that is open. It changes through <see cref="SelectWorkspace"/> only, which refuses a workspace that is not built.</summary>
    public WorkspaceKind CurrentWorkspace
    {
        get => _currentWorkspace;
        private set
        {
            if (SetProperty(ref _currentWorkspace, value))
            {
                OnPropertyChanged(nameof(IsShowWorkspace));
                OnPropertyChanged(nameof(IsEditWorkspace));
                OnPropertyChanged(nameof(IsBibleWorkspace));
            }
        }
    }

    /// <summary>The Show workspace.</summary>
    public ShowWorkspaceViewModel ShowWorkspace { get; } = new();

    /// <summary>All workspaces, in the order of the tool bar.</summary>
    public IReadOnlyList<IWorkspaceViewModel> Workspaces => [ShowWorkspace, EditWorkspace, BibleWorkspace];

    /// <summary>True while the Show workspace is open.</summary>
    public bool IsShowWorkspace => CurrentWorkspace == WorkspaceKind.Show;

    /// <summary>True while the Edit workspace is open.</summary>
    public bool IsEditWorkspace => CurrentWorkspace == WorkspaceKind.Edit;

    /// <summary>True while the Bible workspace is open.</summary>
    public bool IsBibleWorkspace => CurrentWorkspace == WorkspaceKind.Bible;

    /// <summary>True when the source panel is shown.</summary>
    public bool ShowSourcePanel => Prefs.SourcePanelVisible;

    /// <summary>True when the Live column is shown; a narrow window shows the strip above the slides instead.</summary>
    public bool ShowLiveColumn => Prefs.LiveColumnVisible && !IsNarrow;

    /// <summary>True when the arrangement bar is shown for a song.</summary>
    public bool ShowArrangementBar => Prefs.ArrangementBarVisible;

    /// <summary>True when the workspace is built.</summary>
    public bool IsWorkspaceAvailable(WorkspaceKind kind) => Workspaces.Any(w => w.Kind == kind && w.IsAvailable);

    /// <summary>Opens a workspace; one that is not available yet is ignored (its shortcut does nothing).</summary>
    public bool SelectWorkspace(WorkspaceKind kind)
    {
        if (!IsWorkspaceAvailable(kind))
        {
            return false;
        }

        CurrentWorkspace = kind;
        return true;
    }

    /// <summary>Loads preferences, themes, the first service and the lists. Safe to call once, before the window is shown.</summary>
    public async Task InitializeAsync()
    {
        await Prefs.LoadAsync().ConfigureAwait(false);
        await Themes.ReloadAsync(Host.Library).ConfigureAwait(false);
        Show.Execute(new OptionsSet(Prefs.StopAtEndOfItem), CommandOrigin.Operator);
        await Host.Outputs.ApplyAsync(Prefs.ToOutputSettings()).ConfigureAwait(false);
        await Workspace.OpenInitialAsync(DesktopBootstrap.DefaultServiceName(Loc.Language)).ConfigureAwait(false);
        await ServicePanel.RefreshServicesAsync().ConfigureAwait(false);
        await Library.SearchNowAsync(string.Empty).ConfigureAwait(false);
        await Library.RefreshBiblesAsync().ConfigureAwait(false);
        _ui.Post(() =>
        {
            OnPropertyChanged(nameof(PreviewMode));
            OnPropertyChanged(nameof(ShowSourcePanel));
            OnPropertyChanged(nameof(ShowLiveColumn));
            OnPropertyChanged(nameof(ShowArrangementBar));
            Render(Show.State);
        });
    }

    // ------------------------------------------------------------------ state rendering

    private void HandleShowStateChanged(ShowState s)
    {
        _latest = s;
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
        {
            _ui.Post(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                if (!_disposed)
                {
                    Render(_latest);
                }
            });
        }
    }

    private void OnHostChanged() => _ui.Post(() =>
    {
        Status.Refresh();
        RenderPairing();
    });

    private void OnPrefsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(UiPreferences.PreviewMode):
                OnPropertyChanged(nameof(PreviewMode));
                break;
            case nameof(UiPreferences.StopAtEndOfItem):
                Show.Execute(new OptionsSet(Prefs.StopAtEndOfItem), CommandOrigin.Operator);
                break;
            case nameof(UiPreferences.SourcePanelVisible):
                OnPropertyChanged(nameof(ShowSourcePanel));
                break;
            case nameof(UiPreferences.LiveColumnVisible):
                OnPropertyChanged(nameof(ShowLiveColumn));
                break;
            case nameof(UiPreferences.ArrangementBarVisible):
                OnPropertyChanged(nameof(ShowArrangementBar));
                break;
        }
    }

    private void Render(ShowState s)
    {
        State = s;
        ServicePanel.Update(s);
        Grid.Update(s);
        RenderLive(s);
        OnPropertyChanged(nameof(HasService));
    }

    // ------------------------------------------------------------------ live actions and shortcuts

    /// <summary>Executes a live command as the operator (the only way the UI changes what is live).</summary>
    public CommandResult Execute(ShowCommand command) => Show.Execute(command, CommandOrigin.Operator);

    /// <summary>Handles a mapped shortcut. A shortcut whose function is not available does nothing.</summary>
    public void Handle(KeyAction action)
    {
        // A shortcut runs the same command object as its menu item and its tool bar button (MainViewModel.Menu.cs).
        if (CommandFor(action.Command) is var (command, parameter))
        {
            if (command.CanExecute(parameter))
            {
                command.Execute(parameter);
            }

            return;
        }

        switch (action.Command)
        {
            case KeyCommand.Next:
                Next();
                break;
            case KeyCommand.Previous:
                Previous();
                break;
            case KeyCommand.NextItem:
                SelectItemOffset(1);
                break;
            case KeyCommand.PreviousItem:
                SelectItemOffset(-1);
                break;
            case KeyCommand.JumpSection:
                Execute(new SectionJump(action.Kind, action.Number));
                break;
            case KeyCommand.Blank:
                Blank();
                break;
            case KeyCommand.Logo:
                Logo();
                break;
            case KeyCommand.ClearText:
                ClearText();
                break;
            case KeyCommand.ClearAll:
                ClearAll();
                break;
            case KeyCommand.FocusSearch:
                SearchCommand.Execute(null);
                break;
            case KeyCommand.LowerThirdInput:
                OpenPrompt(PromptKind.LowerThird);
                break;
            case KeyCommand.StageMessageInput:
                OpenPrompt(PromptKind.StageMessage);
                break;
            case KeyCommand.Take:
                Take();
                break;
            case KeyCommand.NewService:
                Run(ServicePanel.NewServiceCommand);
                break;
            case KeyCommand.EditSong:
                Run(EditSelectedSongCommand);
                break;
            case KeyCommand.OpenSettings:
                Run(OpenSettingsCommand);
                break;
            case KeyCommand.WorkspaceShow:
                SelectWorkspace(WorkspaceKind.Show);
                break;
            case KeyCommand.WorkspaceEdit:
                SelectWorkspace(WorkspaceKind.Edit);
                break;
            case KeyCommand.WorkspaceBible:
                SelectWorkspace(WorkspaceKind.Bible);
                break;
        }
    }

    /// <summary>A shortcut runs its command only when the command may run (not while it is still busy with the previous press).</summary>
    private static void Run(System.Windows.Input.ICommand command)
    {
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    // ------------------------------------------------------------------ errors and lifetime

    /// <summary>Shows an error banner (UI thread safe).</summary>
    public void ReportError(Exception ex) => _ui.Post(() => ErrorMessage = Loc.Format("Error.Storage", ex.Message));

    /// <summary>Tells the operator that an edit became a local copy (UI thread safe).</summary>
    public void ReportSavedAsCopy(string name) => _ui.Post(() => ErrorMessage = Loc.Format("Notice.SavedAsCopy", name));

    /// <summary>Hides the error banner.</summary>
    [RelayCommand]
    private void DismissError() => ErrorMessage = null;

    private void OnLibrarySynced() => _ = RefreshAfterSyncAsync();

    private void OnLoadedServiceSynced(long id) => _ = ReloadServiceAsync(id);

    private async Task ReloadServiceAsync(long id)
    {
        try
        {
            await Workspace.ReloadAsync(id).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is Pfc.Storage.StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            ReportError(ex);
        }
    }

    /// <summary>
    /// A sync changed the library in the background: lists and thumbnails are read again. The open service is only read again when
    /// its stored form changed; what is live does not change (G-6).
    /// </summary>
    private async Task RefreshAfterSyncAsync()
    {
        try
        {
            await Themes.ReloadAsync(Host.Library).ConfigureAwait(false);
            _ui.Post(Grid.Invalidate);
            await ServicePanel.RefreshServicesAsync().ConfigureAwait(false);
            await Library.SearchNowAsync(Library.SearchText).ConfigureAwait(false);
            await Library.RefreshBiblesAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is Pfc.Storage.StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            ReportError(ex);
        }
    }

    /// <summary>Waits for pending preference writes (call before the app exits).</summary>
    public Task FlushAsync() => Prefs.FlushAsync();

    /// <inheritdoc />
    public void Dispose()
    {
        _disposed = true;
        DisposeLive();
        DisposeScreens();
        DisposeMenu();
        DisposeEdit();
        DisposeBible();
        Library.Dispose();
        Workspace.Dispose();
        Host.Show.StateChanged -= HandleShowStateChanged;
        Host.Outputs.Changed -= OnHostChanged;
        Host.Remote.Changed -= OnHostChanged;
        Host.Sync.LibraryChanged -= OnLibrarySynced;
        Host.Sync.LoadedServiceChanged -= OnLoadedServiceSynced;
        CentralSync.Dispose();
        Prefs.PropertyChanged -= OnPrefsChanged;
    }

    // Hooks of the areas; each one is implemented, when needed, in the partial file of that area.
    partial void OnLiveCreated();

    partial void OnScreensCreated();

    partial void OnMenuCreated();

    partial void OnEditCreated();

    partial void OnBibleCreated();

    partial void RenderLive(ShowState s);

    partial void DisposeLive();

    partial void DisposeScreens();

    partial void DisposeMenu();

    partial void DisposeEdit();

    partial void DisposeBible();
}
