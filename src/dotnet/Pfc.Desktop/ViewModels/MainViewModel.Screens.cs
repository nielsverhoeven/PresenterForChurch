// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;

namespace Pfc.Desktop.ViewModels;

/// <summary>Settings, outputs and phones (work package UX5): one settings window with a page for each.</summary>
public sealed partial class MainViewModel
{
    private SettingsViewModel? _settings;
    private SettingsPage _noticePage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSettingsNotice))]
    private string? _settingsNotice;

    /// <summary>
    /// The settings window's view model. There is one for as long as the application runs: an import goes on when the window
    /// is closed, and edits on the Outputs page that wait for Apply are still known when it opens again.
    /// </summary>
    public SettingsViewModel Settings => _settings ??= new SettingsViewModel(this, _picker);

    /// <summary>The dispatcher of the UI thread, for the pages of the settings window.</summary>
    internal IUiDispatcher Ui => _ui;

    /// <summary>The clock, for the pages of the settings window.</summary>
    internal TimeProvider Time => _time;

    /// <summary>
    /// Opens the settings window on a page. This is the meeting point for every other area: a menu item, a tool bar button or a
    /// status item that wants "the outputs" or "the phones" calls it with that page. When the window is open already it comes
    /// forward and shows the page.
    /// </summary>
    public Task OpenSettings(SettingsPage page)
    {
        SettingsViewModel settings = Settings;
        _ui.Post(() =>
        {
            settings.Open(page);
            _screens.Show(settings, Loc.Get("Screen.Settings"));
        });
        return Task.CompletedTask;
    }

    /// <summary>Opens the settings window.</summary>
    [RelayCommand]
    private Task OpenSettingsAsync() => OpenSettings(SettingsPage.General);

    /// <summary>Opens the Outputs page of the settings window.</summary>
    [RelayCommand]
    private Task OpenOutputsAsync() => OpenSettings(SettingsPage.Outputs);

    /// <summary>Opens the Phones page of the settings window.</summary>
    [RelayCommand]
    private Task OpenRemoteAsync() => OpenSettings(SettingsPage.Phones);

    // ------------------------------------------------------------------ results of work that ended while the window was closed

    /// <summary>True while there is a result to show (<see cref="SettingsNotice"/>).</summary>
    public bool HasSettingsNotice => !string.IsNullOrEmpty(SettingsNotice);

    /// <summary>
    /// Shows a result of the settings window in the main window, in a strip that is never a dialog: an import that ended while
    /// the window was closed. "Show" opens <paramref name="page"/>. Safe from any thread.
    /// </summary>
    public void ShowSettingsNotice(SettingsPage page, string text) => _ui.Post(() =>
    {
        _noticePage = page;
        SettingsNotice = text;
    });

    /// <summary>Opens the settings page that the notice is about and removes the notice.</summary>
    [RelayCommand]
    private Task ShowSettingsNoticePageAsync()
    {
        SettingsNotice = null;
        return OpenSettings(_noticePage);
    }

    /// <summary>Removes the notice.</summary>
    [RelayCommand]
    private void DismissSettingsNotice() => SettingsNotice = null;

    partial void DisposeScreens() => _settings?.Shutdown();

    // ------------------------------------------------------------------ import from SongSelect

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
}
