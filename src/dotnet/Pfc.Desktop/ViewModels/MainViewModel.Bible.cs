// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Storage;

namespace Pfc.Desktop.ViewModels;

/// <summary>The Bible workspace (work package UX7).</summary>
public sealed partial class MainViewModel
{
    /// <summary>The Bible workspace as the shell sees it.</summary>
    public BibleWorkspaceViewModel BibleWorkspace { get; } = new();

    /// <summary>The content of the Bible workspace: look up a passage, add it or show it, download translations.</summary>
    public BibleViewModel Bible { get; private set; } = null!;

    partial void OnBibleCreated()
    {
        Bible = new BibleViewModel(Host.Library, Workspace, Host.Show, Themes, Prefs, _ui, ReportError);
        Bible.ImportRequested += OnBibleImportRequested;
        Bible.ShownLive += OnBibleShownLive;
        Bible.Downloads.BiblesChanged += OnBiblesInstalled;
        // The library panel reads the translations at start-up and after an import in the settings; the workspace follows it.
        Library.Bibles.CollectionChanged += OnLibraryBiblesChanged;
        PropertyChanged += OnBibleWorkspaceChanged;
        // "Add a Bible passage" in the service panel leads here: the workspace is the one place to look a passage up.
        Sources.BibleRequested += OnBibleRequested;
    }

    private void OnBibleRequested() => SelectWorkspace(WorkspaceKind.Bible);

    partial void DisposeBible()
    {
        Bible.ImportRequested -= OnBibleImportRequested;
        Bible.ShownLive -= OnBibleShownLive;
        Bible.Downloads.BiblesChanged -= OnBiblesInstalled;
        Library.Bibles.CollectionChanged -= OnLibraryBiblesChanged;
        PropertyChanged -= OnBibleWorkspaceChanged;
        Sources.BibleRequested -= OnBibleRequested;
        Bible.Dispose();
    }

    /// <summary>
    /// Opens the Bible workspace on its "Download free Bibles" page. A meeting point for the menu (File, Import, Download free Bibles) and the
    /// import page of the settings.
    /// </summary>
    [RelayCommand]
    private void OpenBibleDownloads()
    {
        if (SelectWorkspace(WorkspaceKind.Bible))
        {
            Bible.OpenDownloads();
        }
    }

    private void OnBibleImportRequested() => _ = OpenSettings(SettingsPage.Import);

    // After "Show now" the operator pages through the passage: the slides of the live item are in the Show workspace.
    private void OnBibleShownLive() => SelectWorkspace(WorkspaceKind.Show);

    private void OnLibraryBiblesChanged(object? sender, NotifyCollectionChangedEventArgs e) => Bible.ScheduleRefresh(contentChanged: true);

    private void OnBibleWorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IsBibleWorkspace) && IsBibleWorkspace)
        {
            Bible.OnOpened();
        }
    }

    private void OnBiblesInstalled() => _ = AfterBiblesInstalledAsync();

    /// <summary>New translations: the lists follow, and passages of the open service that waited for a translation get their slides.</summary>
    private async Task AfterBiblesInstalledAsync()
    {
        try
        {
            await Bible.RefreshTranslationsAsync(contentChanged: true).ConfigureAwait(false);
            await Library.RefreshBiblesAsync().ConfigureAwait(false);
            await Workspace.RecompileAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StorageException or Microsoft.Data.Sqlite.SqliteException or ObjectDisposedException)
        {
            if (!_disposed)
            {
                ReportError(ex);
            }
        }
    }
}
