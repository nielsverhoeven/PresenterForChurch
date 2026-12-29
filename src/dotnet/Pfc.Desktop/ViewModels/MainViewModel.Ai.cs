// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Ai;

namespace Pfc.Desktop.ViewModels;

/// <summary>AI tools: the access they get and the page of the settings.</summary>
public sealed partial class MainViewModel
{
    /// <summary>The "AI tools" settings and the state in the status bar.</summary>
    public AiToolsViewModel AiTools { get; private set; } = null!;

    partial void OnAiCreated() => AiTools = new AiToolsViewModel(
        new AiAccess(new DesktopTools(Host, Workspace, () => Prefs is { AiEnabled: true, AiLiveControl: true }, OnSongSavedAsync), _time),
        Prefs,
        _ui,
        Path.GetDirectoryName(Path.GetFullPath(Host.Library.Path))!);

    [RelayCommand]
    private Task OpenAiToolsAsync() => OpenSettings(SettingsPage.AiTools);

    partial void DisposeAi() => AiTools.Dispose();
}
