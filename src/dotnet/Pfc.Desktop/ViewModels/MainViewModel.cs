// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;
using Pfc.Show;
using Pfc.Storage;

namespace Pfc.Desktop.ViewModels;

/// <summary>
/// The main window. Every live action goes through <see cref="ShowController.Execute"/> with <see cref="CommandOrigin.Operator"/> (G-6);
/// everything shown is rendered from <see cref="ShowState"/>, which is marshalled to the UI thread and coalesced.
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
    private bool _isBlank;

    [ObservableProperty]
    private bool _isLogo;

    [ObservableProperty]
    private bool _isTextClear;

    [ObservableProperty]
    private bool _isAllClear;

    [ObservableProperty]
    private bool _isNarrow;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private PromptViewModel? _prompt;

    [ObservableProperty]
    private SlideTileViewModel? _previewTile;

    [ObservableProperty]
    private string? _pairingPrompt;

    /// <summary>The short check code of the pending pairing; the operator compares it with the phone.</summary>
    [ObservableProperty]
    private string? _pairingCheckCode;

    /// <summary>Address, request count and the instruction for the pending pairing.</summary>
    [ObservableProperty]
    private string? _pairingDetail;

    /// <summary>True when more than one device asked to pair with the same code (an attempt to intercept).</summary>
    [ObservableProperty]
    private bool _pairingWarn;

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

        Library.EditSongRequested += id => _ = OpenSongEditorAsync(id);
        Host.Show.StateChanged += HandleShowStateChanged;
        Host.Outputs.Changed += OnHostChanged;
        Host.Outputs.AudienceScreenClosed += OnAudienceScreenClosed;
        Host.Remote.Changed += OnHostChanged;
        Host.Sync.LibraryChanged += OnLibrarySynced;
        Host.Sync.LoadedServiceChanged += OnLoadedServiceSynced;
        Workspace.SavedAsCopy += ReportSavedAsCopy;
        Workspace.ServicesChanged += () => _ = ServicePanel.RefreshServicesAsync();
        Prefs.PropertyChanged += OnPrefsChanged;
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

    /// <summary>The operator closed the audience window (Esc / Alt+F4 on the primary monitor): the switch goes off in the UI as well.</summary>
    private void OnAudienceScreenClosed() => _ui.Post(() => Prefs.AudienceScreenEnabled = false);

    private void OnHostChanged() => _ui.Post(() =>
    {
        Status.Refresh();
        PairingRequestInfo? pending = Host.Remote.PendingPairing;
        PairingPrompt = pending is null ? null : Loc.Format("Pairing.Prompt", pending.DeviceName, pending.Platform, Loc.Get("Role." + RoleOf(pending.Role)));
        PairingCheckCode = pending is null || pending.CheckCode.Length == 0 ? null : pending.CheckCode;
        PairingWarn = pending is { RequestsForCode: > 1 };
        PairingDetail = pending is null
            ? null
            : Loc.Format("Pairing.Detail", pending.RemoteAddress.Length == 0 ? Loc.Get("Pairing.UnknownAddress") : pending.RemoteAddress)
              + (PairingWarn ? " " + Loc.Format("Pairing.MultipleRequests", pending.RequestsForCode) : string.Empty)
              + " " + Loc.Get("Pairing.CheckInstruction");
    });

    private static string RoleOf(string role) => role switch
    {
        "operator" => nameof(RemoteRole.Operator),
        "stage-viewer" => nameof(RemoteRole.StageViewer),
        _ => nameof(RemoteRole.Remote),
    };

    /// <summary>Lets the device that waits for confirmation pair.</summary>
    [RelayCommand]
    private void AllowPairing() => Host.Remote.RespondToPairing(true);

    /// <summary>Refuses the device that waits for confirmation.</summary>
    [RelayCommand]
    private void DenyPairing() => Host.Remote.RespondToPairing(false);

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
        }
    }

    private void Render(ShowState s)
    {
        State = s;
        IsBlank = s.Blank;
        IsLogo = s.Logo;
        IsTextClear = s.Live is null;
        IsAllClear = s.Live is null && !s.Logo && s.LowerThird is null && s.Announcement is null && s.Message is null;
        ServicePanel.Update(s);
        Grid.Update(s);
        Live.Update(s);
        PreviewTile = s.Preview is { } p
            ? new SlideTileViewModel(p.ItemId, p.Index, p.Slide, Themes.Get(p.ThemeId), static _ => { })
            : null;
        OnPropertyChanged(nameof(HasService));
    }

    // ------------------------------------------------------------------ live actions

    /// <summary>Executes a live command as the operator (the only way the UI changes what is live).</summary>
    public CommandResult Execute(ShowCommand command) => Show.Execute(command, CommandOrigin.Operator);

    /// <summary>Toggles Blank (F1).</summary>
    [RelayCommand]
    private void Blank() => Execute(new OutputBlank(!Show.State.Blank));

    /// <summary>Toggles Logo (F2).</summary>
    [RelayCommand]
    private void Logo() => Execute(new OutputLogo(!Show.State.Logo));

    /// <summary>Clears the text layer (F3).</summary>
    [RelayCommand]
    private void ClearText() => Execute(new OutputClear(ClearLayer.Slide));

    /// <summary>Clears everything (F4).</summary>
    [RelayCommand]
    private void ClearAll() => Execute(new OutputClear(ClearLayer.All));

    /// <summary>Next slide.</summary>
    [RelayCommand]
    private void Next() => Execute(new SlideNext());

    /// <summary>Previous slide.</summary>
    [RelayCommand]
    private void Previous() => Execute(new SlidePrev());

    /// <summary>Puts the preview slide live (preview mode).</summary>
    [RelayCommand]
    private void Take() => Execute(new Take());

    /// <summary>Handles a mapped shortcut.</summary>
    public void Handle(KeyAction action)
    {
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
                Library.FocusSearch();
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
        }
    }

    private void SelectItemOffset(int delta)
    {
        ShowState s = Show.State;
        IReadOnlyList<OutlineItem>? items = s.Service?.Items;
        if (items is null || items.Count == 0)
        {
            return;
        }

        int current = items.ToList().FindIndex(i => i.ItemId == s.SelectedItemId);
        int target = Math.Clamp(current < 0 ? 0 : current + delta, 0, items.Count - 1);
        if (target != current)
        {
            Execute(new ItemSelect(items[target].ItemId));
        }
    }

    private void OpenPrompt(PromptKind kind) => Prompt = new PromptViewModel(kind, Show, () => Prompt = null);

    // ------------------------------------------------------------------ screens and errors

    /// <summary>Shows an error banner (UI thread safe).</summary>
    public void ReportError(Exception ex) => _ui.Post(() => ErrorMessage = Loc.Format("Error.Storage", ex.Message));

    /// <summary>Tells the operator that an edit became a local copy (UI thread safe).</summary>
    public void ReportSavedAsCopy(string name) => _ui.Post(() => ErrorMessage = Loc.Format("Notice.SavedAsCopy", name));

    /// <summary>Hides the error banner.</summary>
    [RelayCommand]
    private void DismissError() => ErrorMessage = null;

    /// <summary>Opens the settings screen.</summary>
    [RelayCommand]
    private void OpenSettings() => _screens.Show(new SettingsViewModel(this, _picker), Loc.Get("Screen.Settings"));

    /// <summary>Opens the themes screen.</summary>
    [RelayCommand]
    private async Task OpenThemesAsync()
    {
        var vm = new ThemesViewModel(Host.Library, _ui, ReportError);
        vm.SavedAsCopy += ReportSavedAsCopy;
        vm.ThemesChanged += () => _ = OnThemesChangedAsync();
        await vm.LoadAsync().ConfigureAwait(false);
        _ui.Post(() => _screens.Show(vm, Loc.Get("Screen.Themes")));
    }

    /// <summary>Opens the outputs screen.</summary>
    [RelayCommand]
    private void OpenOutputs() => _screens.Show(new OutputsViewModel(Host.Outputs, Prefs, _picker, _ui, ReportError), Loc.Get("Screen.Outputs"));

    /// <summary>Opens the remote devices screen.</summary>
    [RelayCommand]
    private async Task OpenRemoteAsync()
    {
        var vm = new RemoteViewModel(Host.Remote, _time, _ui, ReportError);
        await vm.RefreshAsync().ConfigureAwait(false);
        _ui.Post(() => _screens.Show(vm, Loc.Get("Screen.Remote")));
    }

    private SongSelectViewModel? _songSelect;

    /// <summary>Opens the "Import from SongSelect" screen (a browser next to the songs the user downloaded there).</summary>
    [RelayCommand]
    private async Task OpenSongSelectAsync()
    {
        // One screen at a time: while its window is open the same view model is shown again (and no second folder watcher starts).
        SongSelectViewModel? vm = _songSelect is { IsDisposed: false } open ? open : null;
        if (vm is null)
        {
            vm = new SongSelectViewModel(Host.Library, Workspace, _picker, _ui, ReportError);
            vm.SongsChanged += () => _ = OnSongSavedAsync();
            _songSelect = vm;
            await vm.StartAsync().ConfigureAwait(false);
        }

        _ui.Post(() => _screens.Show(vm, Loc.Get("Screen.SongSelect")));
    }

    /// <summary>Opens the song editor for a song (null = new song).</summary>
    public async Task OpenSongEditorAsync(long? songId)
    {
        try
        {
            Song? song = songId is { } id ? await Host.Library.Songs.GetAsync(id).ConfigureAwait(false) : null;
            var vm = new SongEditorViewModel(Host.Library, song, _ui, ReportError);
            vm.Saved += () => _ = OnSongSavedAsync();
            vm.SavedAsCopy += ReportSavedAsCopy;
            _ui.Post(() => _screens.Show(vm, Loc.Get("Screen.SongEditor")));
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            ReportError(ex);
        }
    }

    /// <summary>Opens the song editor for the song of the selected service item.</summary>
    [RelayCommand]
    private async Task EditSelectedSongAsync()
    {
        string? id = Show.State.SelectedItemId;
        long? songId = Workspace.Current?.Items.OfType<SongItem>().FirstOrDefault(i => i.Id == id)?.SongId;
        if (songId is not null)
        {
            await OpenSongEditorAsync(songId).ConfigureAwait(false);
        }
    }

    private async Task OnSongSavedAsync()
    {
        try
        {
            await Workspace.RecompileAsync().ConfigureAwait(false);
            await Library.SearchNowAsync(Library.SearchText).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            ReportError(ex);
        }
    }

    /// <summary>Reloads the themes everywhere after they changed outside the theme screen (for example by an import).</summary>
    internal Task NotifyThemesChangedAsync() => OnThemesChangedAsync();

    private async Task OnThemesChangedAsync()
    {
        try
        {
            await Themes.ReloadAsync(Host.Library).ConfigureAwait(false);
            if (Host is IThemeAwareHost themeAware)
            {
                await themeAware.ThemesChangedAsync().ConfigureAwait(false);
            }

            _ui.Post(Grid.Invalidate);
            await Workspace.RecompileAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            ReportError(ex);
        }
    }

    private void OnLibrarySynced() => _ = RefreshAfterSyncAsync();

    private void OnLoadedServiceSynced(long id) => _ = ReloadServiceAsync(id);

    private async Task ReloadServiceAsync(long id)
    {
        try
        {
            await Workspace.ReloadAsync(id).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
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
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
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
        Library.Dispose();
        Workspace.Dispose();
        Host.Show.StateChanged -= HandleShowStateChanged;
        Host.Outputs.Changed -= OnHostChanged;
        Host.Outputs.AudienceScreenClosed -= OnAudienceScreenClosed;
        Host.Remote.Changed -= OnHostChanged;
        Host.Sync.LibraryChanged -= OnLibrarySynced;
        Host.Sync.LoadedServiceChanged -= OnLoadedServiceSynced;
        CentralSync.Dispose();
        Prefs.PropertyChanged -= OnPrefsChanged;
    }
}
