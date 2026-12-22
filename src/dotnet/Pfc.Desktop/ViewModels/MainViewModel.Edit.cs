// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Hosting;
using Pfc.Storage;
using Pfc.Desktop.Services;

namespace Pfc.Desktop.ViewModels;

/// <summary>Song editor and themes (work package UX6).</summary>
public sealed partial class MainViewModel
{
    /// <summary>The Edit workspace.</summary>
    public EditWorkspaceViewModel EditWorkspace { get; } = new();

    /// <summary>The file dialogs of the main window, for the editors.</summary>
    internal IFilePicker FilePicker => _picker;

    partial void OnEditCreated()
    {
        EditWorkspace.Attach(this, _ui);
        Library.EditSongRequested += OnEditSongRequested;
    }

    partial void DisposeEdit()
    {
        Library.EditSongRequested -= OnEditSongRequested;
        EditWorkspace.Detach();
    }

    private void OnEditSongRequested(long? songId) => _ = OpenSongEditorAsync(songId);

    /// <summary>Opens the theme editor in the Edit workspace.</summary>
    [RelayCommand]
    private Task OpenThemesAsync() => EditWorkspace.OpenThemesAsync();

    /// <summary>
    /// Opens the song editor for a song (null = new song) in the Edit workspace. A fixed meeting point for the other areas.
    /// </summary>
    public Task OpenSongEditorAsync(long? songId) => EditWorkspace.OpenSongAsync(songId);

    /// <summary>Opens the song editor for the song of the selected service item.</summary>
    [RelayCommand]
    private async Task EditSelectedSongAsync()
    {
        if (EditWorkspace.SelectedSongId() is { } songId)
        {
            await OpenSongEditorAsync(songId).ConfigureAwait(false);
        }
    }

    /// <summary>After a song was saved or deleted: the open service and the library lists follow.</summary>
    internal async Task OnSongSavedAsync()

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

    /// <summary>The last change of the number of song lines per output being carried through (for tests and shutdown order).</summary>
    internal Task SongLinesApplied { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// After the number of lines of an output changed: the songs of the open service are divided again. What is live stays on
    /// screen; the new division counts from the next click.
    /// </summary>
    private async Task ApplySongLinesAsync(Task previous)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        try
        {
            await Prefs.FlushAsync().ConfigureAwait(false);
            await Workspace.RecompileAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException or ObjectDisposedException)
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

            _ui.Post(() =>
            {
                Grid.Invalidate();
                EditWorkspace.OnThemesReloaded();
            });
            await Workspace.RecompileAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException)
        {
            ReportError(ex);
        }
    }
}
