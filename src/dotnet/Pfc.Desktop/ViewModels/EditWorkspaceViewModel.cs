// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Desktop.ViewModels;

/// <summary>What the Edit workspace waits for while the open song has unsaved changes.</summary>
public enum PendingEdit
{
    /// <summary>Nothing.</summary>
    None,

    /// <summary>Another song (or a new one) was asked for.</summary>
    OpenSong,

    /// <summary>The editor was asked to close.</summary>
    Close,
}

/// <summary>
/// The Edit workspace: one song editor and the theme editor, inside the main window. The editor stays here when the operator
/// goes to another workspace, so unsaved changes are never lost by switching; one song has one editor. When another song is
/// asked for while this one has unsaved changes, a bar asks what to do with them (never a modal dialog).
/// </summary>
public sealed partial class EditWorkspaceViewModel : ObservableObject, IWorkspaceViewModel
{
    private MainViewModel? _main;
    private IUiDispatcher? _ui;
    private long? _pendingSongId;
    private int _openRequest;
    private bool _ownThemeChange;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSong), nameof(ShowSong), nameof(ShowEmpty))]
    private SongEditorViewModel? _song;

    [ObservableProperty]
    private ThemesViewModel? _themes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSongMode), nameof(ShowSong), nameof(ShowEmpty))]
    private bool _isThemesMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPending))]
    private PendingEdit _pending;

    /// <inheritdoc />
    public WorkspaceKind Kind => WorkspaceKind.Edit;

    /// <inheritdoc />
    public bool IsAvailable => true;

    /// <summary>A constant: the theme gallery (<c>Views/Edit/ThemeGalleryView</c>) is built, so the Themes button of the tool bar opens it in a popover.</summary>
    public static bool IsThemeGalleryAvailable => true;

    /// <summary>The theme gallery of the tool bar.</summary>
    public ThemeGalleryViewModel Gallery { get; } = new();

    /// <summary>True when a song is open in the editor.</summary>
    public bool HasSong => Song is not null;

    /// <summary>True while the song side of the workspace is shown.</summary>
    public bool IsSongMode => !IsThemesMode;

    /// <summary>True when the song editor is shown.</summary>
    public bool ShowSong => IsSongMode && Song is not null;

    /// <summary>True when the song side is shown and no song is open.</summary>
    public bool ShowEmpty => IsSongMode && Song is null;

    /// <summary>True while the bar about unsaved changes is shown.</summary>
    public bool HasPending => Pending != PendingEdit.None;

    /// <summary>Connects the workspace to the main window (called once, from the constructor of <see cref="MainViewModel"/>).</summary>
    internal void Attach(MainViewModel main, IUiDispatcher ui)
    {
        _main = main;
        _ui = ui;
        Gallery.Attach(main, ui);
        main.PropertyChanged += OnMainChanged;
        main.Prefs.PropertyChanged += OnPrefsChanged;
    }

    /// <summary>Disconnects from the main window.</summary>
    internal void Detach()
    {
        if (_main is not null)
        {
            _main.PropertyChanged -= OnMainChanged;
            _main.Prefs.PropertyChanged -= OnPrefsChanged;
        }
    }

    private void OnMainChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.CurrentWorkspace) when _main is { IsEditWorkspace: true } && ShowEmpty:
                // Opening the workspace with nothing in it: start with the song of the selected item, when it is one.
                if (SelectedSongId() is { } id)
                {
                    _ = OpenSongAsync(id);
                }

                break;
            case nameof(MainViewModel.State):
                Gallery.UpdateTarget();
                break;
        }
    }

    private void OnPrefsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(UiPreferences.SectionColorOverrides) or nameof(UiPreferences.SongLinesAudience) or nameof(UiPreferences.SongLinesStream) or nameof(UiPreferences.SongLinesStage))
        {
            Song?.RefreshSlides();
        }
    }

    /// <summary>The song of the selected service item, or null.</summary>
    internal long? SelectedSongId()
    {
        string? id = _main?.Show.State.SelectedItemId;
        return _main?.Workspace.Current?.Items.OfType<SongItem>().FirstOrDefault(i => i.Id == id)?.SongId;
    }

    // ------------------------------------------------------------------ songs

    /// <summary>
    /// Opens a song in the editor (null = a new song) and shows the workspace. The song that is already open is only shown
    /// again; when the open song has unsaved changes the bar asks first.
    /// </summary>
    public async Task OpenSongAsync(long? songId)
    {
        if (_main is not { } main || _ui is not { } ui)
        {
            return;
        }

        // True when the editor that is open answers the request: the same song (show it), or unsaved changes (ask in the bar).
        bool KeepsOpenEditor()
        {
            if (Song is not { } open)
            {
                return false;
            }

            bool same = songId is { } wanted && wanted == open.SongId;
            if (!same && !open.IsDirty)
            {
                return false;
            }

            if (!same)
            {
                _pendingSongId = songId;
                Pending = PendingEdit.OpenSong;
            }

            Present(themes: false);
            if (same)
            {
                SelectAskedSection();
            }

            return true;
        }

        int request = Interlocked.Increment(ref _openRequest);
        if (Song is { } current && ((songId is { } w && w == current.SongId) || current.IsDirty))
        {
            ui.Post(() => KeepsOpenEditor());
            return;
        }

        try
        {
            Song? song = songId is { } id ? await main.Host.Library.Songs.GetAsync(id).ConfigureAwait(false) : null;
            if (songId is not null && song is null)
            {
                return;
            }

            ui.Post(() =>
            {
                // The song was read in the background. A newer request wins, and what the operator typed meanwhile is never replaced unasked.
                if (request != _openRequest || KeepsOpenEditor())
                {
                    return;
                }

                SetSong(new SongEditorViewModel(main.Host.Library, song, ui, main.ReportError, () => main.Themes.DefaultFor(ThemeKind.Song), () => main.Prefs.SectionColorOverrides, () => main.Prefs.SongLines));
                Present(themes: false);
                SelectAskedSection();
            });
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            main.ReportError(ex);
        }
    }

    /// <summary>"Edit this section" in the slide menu names a section: the editor opens with that section selected.</summary>
    private void SelectAskedSection()
    {
        if (_main?.Grid.SectionToEdit is not { } label || Song is not { } editor)
        {
            return;
        }

        _main.Grid.SectionToEdit = null;
        if (editor.Sections.FirstOrDefault(s => string.Equals(s.Label, label, StringComparison.OrdinalIgnoreCase)) is { } section)
        {
            editor.SelectedSection = section;
        }
    }

    private void SetSong(SongEditorViewModel? editor)
    {
        if (Song is { } old)
        {
            old.Saved -= OnSongSaved;
            old.SavedAsCopy -= OnSongSavedAsCopy;
            old.CloseRequested -= CloseSongNow;
        }

        if (editor is not null)
        {
            editor.Saved += OnSongSaved;
            editor.SavedAsCopy += OnSongSavedAsCopy;
            editor.CloseRequested += CloseSongNow;
        }

        Pending = PendingEdit.None;
        Song = editor;
    }

    private void OnSongSaved() => _ = _main?.OnSongSavedAsync();

    private void OnSongSavedAsCopy(string name) => _main?.ReportSavedAsCopy(name);

    private void CloseSongNow()
    {
        SetSong(null);
        if (!IsThemesMode)
        {
            _main?.SelectWorkspace(WorkspaceKind.Show);
        }
    }

    /// <summary>
    /// Raised (UI thread) when the operator asked for something in this workspace, also when it was open already. The view takes
    /// the keyboard focus then.
    /// </summary>
    internal event Action? Presented;

    private void Present(bool themes)
    {
        IsThemesMode = themes;
        _main?.SelectWorkspace(WorkspaceKind.Edit);
        Presented?.Invoke();
    }

    /// <summary>A new song.</summary>
    [RelayCommand]
    private Task NewSongAsync() => OpenSongAsync(null);

    /// <summary>Closes the song editor; with unsaved changes the bar asks first.</summary>
    [RelayCommand]
    private void CloseSong()
    {
        if (Song is { IsDirty: true })
        {
            Pending = PendingEdit.Close;
        }
        else if (Song is not null)
        {
            CloseSongNow();
        }
    }

    /// <summary>Saves the open song (Ctrl+S in the workspace).</summary>
    [RelayCommand]
    private async Task SaveSongAsync()
    {
        if (ShowSong && !HasPending && Song is { } song)
        {
            await song.SaveCommand.ExecuteAsync(null).ConfigureAwait(false);
        }
    }

    /// <summary>The bar: save the changes, then do what was asked. A song that cannot be saved stays open with its problems shown.</summary>
    [RelayCommand]
    private async Task SavePendingAsync()
    {
        if (Song is not { } song)
        {
            return;
        }

        await song.SaveCommand.ExecuteAsync(null).ConfigureAwait(false);
        _ui?.Post(() =>
        {
            if (song.IsDirty)
            {
                Pending = PendingEdit.None;
            }
            else
            {
                ContinuePending();
            }
        });
    }

    /// <summary>The bar: drop the changes and do what was asked.</summary>
    [RelayCommand]
    private void DiscardPending() => ContinuePending();

    /// <summary>The bar: keep editing this song.</summary>
    [RelayCommand]
    private void KeepEditing() => Pending = PendingEdit.None;

    private void ContinuePending()
    {
        PendingEdit what = Pending;
        long? next = _pendingSongId;
        _pendingSongId = null;
        if (what == PendingEdit.OpenSong)
        {
            SetSong(null);
            _ = OpenSongAsync(next);
        }
        else if (what == PendingEdit.Close)
        {
            CloseSongNow();
        }
    }

    // ------------------------------------------------------------------ themes

    /// <summary>Shows the song side of the workspace.</summary>
    [RelayCommand]
    private void ShowSongs() => ShowSongSide();

    private void ShowSongSide()
    {
        IsThemesMode = false;
        Presented?.Invoke();
    }

    /// <summary>Opens the theme editor in the workspace.</summary>
    public async Task OpenThemesAsync()
    {
        if (_main is not { } main || _ui is not { } ui)
        {
            return;
        }

        ThemesViewModel? vm = Themes;
        if (vm is null)
        {
            vm = new ThemesViewModel(main.Host.Library, ui, main.ReportError, main.FilePicker);
            vm.ThemesChanged += () => _ = OnThemesEditedAsync();
            vm.SavedAsCopy += main.ReportSavedAsCopy;
            vm.CloseRequested += CloseThemes;
            await vm.LoadAsync().ConfigureAwait(false);
        }
        else if (!IsThemesMode)
        {
            // Opened again after it was closed: show the themes as they are stored now.
            await vm.LoadAsync(vm.SelectedTheme?.Id).ConfigureAwait(false);
        }

        ui.Post(() =>
        {
            Themes = vm;
            Present(themes: true);
        });
    }

    private void CloseThemes()
    {
        ShowSongSide();
        if (Song is null)
        {
            _main?.SelectWorkspace(WorkspaceKind.Show);
        }
    }

    private async Task OnThemesEditedAsync()
    {
        if (_main is { } main)
        {
            _ownThemeChange = true;
            try
            {
                await main.NotifyThemesChangedAsync().ConfigureAwait(false);
            }
            finally
            {
                _ownThemeChange = false;
            }
        }
    }

    /// <summary>The themes were reloaded everywhere: draw the editor's slides and the gallery again.</summary>
    internal void OnThemesReloaded()
    {
        Song?.RefreshSlides();
        Gallery.Refresh();
        if (!_ownThemeChange && Themes is { } themes)
        {
            // Themes changed outside the theme editor (an import): its list follows.
            _ = themes.LoadAsync(themes.SelectedTheme?.Id);
        }
    }
}

/// <summary>One theme in the gallery.</summary>
public sealed partial class ThemeTileViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isApplied;

    /// <summary>Creates a tile.</summary>
    public ThemeTileViewModel(Theme theme, bool isDefault)
    {
        Theme = theme;
        IsDefault = isDefault;
        Sample = ThemeSamples.For(theme);
    }

    /// <summary>The theme.</summary>
    public Theme Theme { get; }

    /// <summary>Its name.</summary>
    public string Name => Theme.Name;

    /// <summary>True for the theme that the item gets when it has none of its own.</summary>
    public bool IsDefault { get; }

    /// <summary>The slide in the picture.</summary>
    public Slide Sample { get; }
}

/// <summary>
/// The theme gallery in the popover of the Themes button: one picture per theme; a click gives the theme to the selected
/// service item. The slide that is live keeps its look until the operator goes to a slide again.
/// </summary>
public sealed partial class ThemeGalleryViewModel : ObservableObject
{
    private MainViewModel? _main;
    private IUiDispatcher? _ui;
    private ThemeKind? _kind;
    private long? _shownThemeId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTarget), nameof(TargetText))]
    private string? _targetTitle;

    /// <summary>The themes.</summary>
    public ObservableCollection<ThemeTileViewModel> Tiles { get; } = [];

    /// <summary>The line that says which item a click gives the theme to.</summary>
    public string TargetText => Loc.Format("Edit.Gallery.ApplyTo", TargetTitle ?? string.Empty);

    /// <summary>True when a service item is selected, so a theme can be applied.</summary>
    public bool HasTarget => TargetTitle is not null;

    internal void Attach(MainViewModel main, IUiDispatcher ui)
    {
        _main = main;
        _ui = ui;
    }

    /// <summary>Reads the themes from memory (no storage access) and marks the one of the selected item.</summary>
    /// <remarks>
    /// The gallery offers the themes that are made for the kind of the selected item, the general ones, and the one the item has now.
    /// </remarks>
    public void Refresh()
    {
        if (_main is not { } main)
        {
            return;
        }

        ServiceItem? item = SelectedItem();
        _kind = item is null ? null : ThemeLayout.KindFor(item.Kind);
        _shownThemeId = item?.ThemeId;
        long defaultId = main.Themes.DefaultFor(_kind ?? ThemeKind.General).Id;
        Theme[] themes =
        [
            .. main.Themes.All.Values
                .Where(t => _kind is null || t.Kind == _kind || t.Kind == ThemeKind.General || t.Id == defaultId || t.Id == _shownThemeId)
                .OrderByDescending(t => t.Id == defaultId)
                .ThenByDescending(t => t.Kind == _kind)
                .ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase),
        ];
        if (themes.Length == 0)
        {
            themes = [main.Themes.Default];
        }

        Tiles.Clear();
        foreach (Theme theme in themes)
        {
            Tiles.Add(new ThemeTileViewModel(theme, theme.Id == defaultId));
        }

        MarkTarget(item);
    }

    /// <summary>Follows the selected service item; an item of another kind gets other themes.</summary>
    internal void UpdateTarget()
    {
        ServiceItem? item = SelectedItem();
        ThemeKind? kind = item is null ? null : ThemeLayout.KindFor(item.Kind);
        if (Tiles.Count > 0 && (kind != _kind || (item?.ThemeId is { } id && id != _shownThemeId && Tiles.All(t => t.Theme.Id != id))))
        {
            Refresh();
        }
        else
        {
            MarkTarget(item);
        }
    }

    private void MarkTarget(ServiceItem? item)
    {
        string? title = item is null ? null : _main?.Show.State.Service?.Items.FirstOrDefault(i => i.ItemId == item.Id)?.Title;
        TargetTitle = item is null ? null : title ?? string.Empty;
        foreach (ThemeTileViewModel tile in Tiles)
        {
            tile.IsApplied = item is not null && (item.ThemeId is { } id ? tile.Theme.Id == id : tile.IsDefault);
        }
    }

    private ServiceItem? SelectedItem()
    {
        string? id = _main?.Show.State.SelectedItemId;
        return id is null ? null : _main?.Workspace.Current?.Items.FirstOrDefault(i => i.Id == id);
    }

    /// <summary>Gives a theme to the selected service item. The default theme is given as "follow the default".</summary>
    [RelayCommand]
    private async Task ApplyAsync(ThemeTileViewModel? tile)
    {
        if (tile is null || _main is not { } main || SelectedItem() is not { } item)
        {
            return;
        }

        try
        {
            await main.Workspace.SetThemeAsync(item.Id, tile.IsDefault ? null : tile.Theme.Id).ConfigureAwait(false);
            _ui?.Post(UpdateTarget);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            main.ReportError(ex);
        }
    }
}
