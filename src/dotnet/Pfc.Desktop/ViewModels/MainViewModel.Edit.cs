// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Domain;
using Pfc.Storage;

namespace Pfc.Desktop.ViewModels;

/// <summary>Song editor and themes (work package UX6).</summary>
public sealed partial class MainViewModel
{
    /// <summary>The Edit workspace.</summary>
    public EditWorkspaceViewModel EditWorkspace { get; } = new();

    partial void OnEditCreated() => Library.EditSongRequested += OnEditSongRequested;

    partial void DisposeEdit() => Library.EditSongRequested -= OnEditSongRequested;

    private void OnEditSongRequested(long? songId) => _ = OpenSongEditorAsync(songId);

    /// <summary>Opens the themes screen.</summary>
    [RelayCommand]
    private async Task OpenThemesAsync()
    {
        var vm = new ThemesViewModel(Host.Library, _ui, ReportError);
        vm.ThemesChanged += () => _ = OnThemesChangedAsync();
        vm.SavedAsCopy += ReportSavedAsCopy;
        await vm.LoadAsync().ConfigureAwait(false);
        _ui.Post(() => _screens.Show(vm, Loc.Get("Screen.Themes")));
    }

    /// <summary>
    /// Opens the song editor for a song (null = new song). A fixed meeting point for the other areas: until the Edit workspace
    /// is built it opens the existing window.
    /// </summary>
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
}
