// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;

namespace Pfc.Desktop.ViewModels;

/// <summary>Settings, outputs and phones (work package UX5).</summary>
public sealed partial class MainViewModel
{
    /// <summary>
    /// Opens the settings on a page. A fixed meeting point for the other areas: until the settings are one window, the pages
    /// Outputs and Phones open their own existing windows and every other page opens the settings window.
    /// </summary>
    public Task OpenSettings(SettingsPage page) => page switch
    {
        SettingsPage.Outputs => ShowOutputs(),
        SettingsPage.Phones => ShowRemoteAsync(),
        _ => ShowSettings(),
    };

    /// <summary>Opens the settings screen.</summary>
    [RelayCommand]
    private Task OpenSettingsAsync() => OpenSettings(SettingsPage.General);

    /// <summary>Opens the outputs screen.</summary>
    [RelayCommand]
    private Task OpenOutputsAsync() => OpenSettings(SettingsPage.Outputs);

    /// <summary>Opens the remote devices screen.</summary>
    [RelayCommand]
    private Task OpenRemoteAsync() => OpenSettings(SettingsPage.Phones);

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

    private Task ShowSettings()
    {
        _screens.Show(new SettingsViewModel(this, _picker), Loc.Get("Screen.Settings"));
        return Task.CompletedTask;
    }

    private Task ShowOutputs()
    {
        _screens.Show(new OutputsViewModel(Host.Outputs, Prefs, _picker, _ui, ReportError), Loc.Get("Screen.Outputs"));
        return Task.CompletedTask;
    }

    private async Task ShowRemoteAsync()
    {
        var vm = new RemoteViewModel(Host.Remote, _time, _ui, ReportError);
        await vm.RefreshAsync().ConfigureAwait(false);
        _ui.Post(() => _screens.Show(vm, Loc.Get("Screen.Remote")));
    }
}
