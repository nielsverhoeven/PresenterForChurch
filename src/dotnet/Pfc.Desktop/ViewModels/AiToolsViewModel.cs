// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Ai;
using Pfc.Desktop.Resources;
using Pfc.Desktop.Services;

namespace Pfc.Desktop.ViewModels;

/// <summary>
/// The "AI tools" page of the settings and the item in the status bar. Both switches work at once: switching off ends every
/// connection.
/// </summary>
public sealed partial class AiToolsViewModel : ObservableObject, IDisposable
{
    private readonly IUiDispatcher _ui;
    private readonly string _folder;
    private bool _started;
    private bool _disposed;

    [ObservableProperty]
    private string _stateText = string.Empty;

    [ObservableProperty]
    private string _lastText = string.Empty;

    [ObservableProperty]
    private string _barText = string.Empty;

    [ObservableProperty]
    private StatusLevel _level;

    [ObservableProperty]
    private string _actionText = string.Empty;

    /// <summary>Creates the page.</summary>
    /// <param name="access">The access; owned from here on.</param>
    /// <param name="prefs">The preferences with both switches.</param>
    /// <param name="ui">The dispatcher.</param>
    /// <param name="folder">Where the extension file for Claude is written.</param>
    public AiToolsViewModel(AiAccess access, UiPreferences prefs, IUiDispatcher ui, string folder)
    {
        Access = access;
        Prefs = prefs;
        _ui = ui;
        _folder = folder;
        Prefs.PropertyChanged += OnPrefsChanged;
        Access.Changed += OnAccessChanged;
        Refresh();
    }

    /// <summary>The access.</summary>
    public AiAccess Access { get; }

    /// <summary>The preferences.</summary>
    public UiPreferences Prefs { get; }

    /// <summary>The command that adds the application to Claude Code.</summary>
    public string ClaudeCodeCommand { get; } = ClaudeExtension.ClaudeCodeCommand();

    /// <summary>The configuration for other tools.</summary>
    public string ConfigurationJson { get; } = ClaudeExtension.ConfigurationJson();

    /// <summary>Puts a text on the clipboard; the view supplies it.</summary>
    public Func<string, Task>? WriteClipboard { get; set; }

    /// <summary>Opens a file with the program that belongs to it; false when there is none (tests replace it).</summary>
    public Func<string, bool> OpenFile { get; set; } = OpenWithShell;

    /// <summary>From now on the access follows the preference. Called when the application is ready to answer.</summary>
    public void Begin()
    {
        _started = true;
        Apply();
    }

    private void Apply()
    {
        if (!_started || _disposed)
        {
            return;
        }

        if (Prefs.AiEnabled)
        {
            Access.Start();
        }
        else
        {
            Access.Stop();
        }
    }

    [RelayCommand]
    private async Task ConnectClaudeAsync()
    {
        string path;
        try
        {
            path = await Task.Run(() => ClaudeExtension.Write(_folder)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ActionText = Loc.Format("Settings.Ai.WriteFailed", ex.Message);
            return;
        }

        // Connecting without allowing would only lead to refusals.
        Prefs.AiEnabled = true;
        ActionText = Loc.Format(OpenFile(path) ? "Settings.Ai.Opened" : "Settings.Ai.NotOpened", path);
    }

    [RelayCommand]
    private async Task CopyAsync(string text)
    {
        if (WriteClipboard is { } write)
        {
            await write(text).ConfigureAwait(true);
            ActionText = Loc.Get("Settings.Ai.Copied");
        }
    }

    private void OnPrefsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UiPreferences.AiEnabled))
        {
            Apply();
        }
    }

    private void OnAccessChanged() => _ui.Post(() =>
    {
        if (!_disposed)
        {
            Refresh();
        }
    });

    private void Refresh()
    {
        string clients = string.Join(", ", Access.Clients);
        StateText = Access.IsTaken ? Loc.Get("Settings.Ai.StateTaken")
            : clients.Length > 0 ? Loc.Format("Settings.Ai.StateConnected", clients)
            : Loc.Get("Settings.Ai.StateNone");
        BarText = Access.IsTaken ? Loc.Get("Settings.Ai.BarProblem") : clients.Length > 0 ? Loc.Format("Settings.Ai.BarConnected", clients) : Loc.Get("Settings.Ai.Bar");
        Level = Access.IsTaken ? StatusLevel.Orange : clients.Length > 0 ? StatusLevel.Green : StatusLevel.Grey;
        LastText = Access.LastActivity is { } last
            ? Loc.Format(last.Succeeded ? "Settings.Ai.Last" : "Settings.Ai.LastRefused", last.At.ToLocalTime().ToString("t", System.Globalization.CultureInfo.CurrentCulture), last.Client, last.ToolTitle)
            : string.Empty;
    }

    private static bool OpenWithShell(string path)
    {
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException or FileNotFoundException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _disposed = true;
        Prefs.PropertyChanged -= OnPrefsChanged;
        Access.Changed -= OnAccessChanged;
        Access.Dispose();
    }
}
