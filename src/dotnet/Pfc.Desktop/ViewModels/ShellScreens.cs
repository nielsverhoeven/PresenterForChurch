// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Resources;

namespace Pfc.Desktop.ViewModels;

/// <summary>A secondary screen that is smaller than the usual window.</summary>
public interface IScreenSize
{
    /// <summary>Width of the window.</summary>
    double ScreenWidth { get; }

    /// <summary>Height of the window.</summary>
    double ScreenHeight { get; }
}

/// <summary>One shortcut: the keys and what they do.</summary>
/// <param name="Keys">The keys, as on the keyboard.</param>
/// <param name="Action">What they do, in the words of the menu.</param>
public sealed record ShortcutRow(string Keys, string Action);

/// <summary>A group of shortcuts under a heading.</summary>
/// <param name="Title">The heading.</param>
/// <param name="Rows">The shortcuts.</param>
public sealed record ShortcutGroup(string Title, IReadOnlyList<ShortcutRow> Rows);

/// <summary>The list of shortcuts (Help menu). The actions carry the names of their menu items.</summary>
public sealed partial class ShortcutsViewModel : IScreenViewModel, IScreenSize
{
    /// <inheritdoc />
    public event Action? CloseRequested;

    /// <inheritdoc />
    public double ScreenWidth => 760;

    /// <inheritdoc />
    public double ScreenHeight => 640;

    /// <summary>The shortcuts, grouped as the menus are.</summary>
    public IReadOnlyList<ShortcutGroup> Groups { get; }

    /// <summary>Creates the list. A workspace that is not built has no shortcut to show.</summary>
    public ShortcutsViewModel(bool editWorkspace = true, bool bibleWorkspace = true) => Groups =
    [
        new(Plain("Shell.Menu.Live"),
        [
            Row("→   Space   PageDown", "Shell.Menu.Next"),
            Row("←   PageUp", "Shell.Menu.Previous"),
            Row("↓", "Shell.Menu.NextItem"),
            Row("↑", "Shell.Menu.PreviousItem"),
            Row("1 – 9", "Shell.Shortcuts.JumpVerse"),
            Row("R", "Shell.Shortcuts.JumpChorus"),
            Row("B", "Shell.Shortcuts.JumpBridge"),
            Row("F1", "Shell.Menu.Blank"),
            Row("F2", "Shell.Menu.Logo"),
            Row("F3", "Shell.Menu.ClearText"),
            Row("F4", "Shell.Menu.ClearAll"),
            Row("Ctrl+L", "Shell.Menu.NameAndRole"),
            Row("Ctrl+M", "Shell.Menu.StageMessage"),
            Row("Ctrl+Enter", "Shell.Menu.Take"),
        ]),
        new(Plain("Shell.Shortcuts.Prepare"),
        [
            Row("Ctrl+N", "Shell.Menu.NewService"),
            Row("Ctrl+F", "Shell.Menu.Search"),
            Row("Ctrl+E", "Shell.Menu.EditSong"),
            .. editWorkspace ? [Row("Ctrl+S", "Shell.Shortcuts.SaveSong")] : Array.Empty<ShortcutRow>(),
            Row("Alt+↑", "Shell.Menu.MoveUp"),
            Row("Alt+↓", "Shell.Menu.MoveDown"),
            Row("Delete", "Shell.Menu.RemoveItem"),
        ]),
        new(Plain("Shell.Shortcuts.Window"),
        [
            Row("Alt", "Shell.Shortcuts.OpenMenu"),
            Row("Ctrl+1", "Shell.Workspace.Show"),
            .. editWorkspace ? [Row("Ctrl+2", "Shell.Workspace.Edit")] : Array.Empty<ShortcutRow>(),
            .. bibleWorkspace ? [Row("Ctrl+3", "Shell.Workspace.Bible")] : Array.Empty<ShortcutRow>(),
            Row("Ctrl+,", "Shell.Menu.Settings"),
            Row("Esc", "Shell.Shortcuts.CloseWindow"),
        ]),
    ];

#pragma warning disable CA1822 // bound from XAML: must be an instance member
    /// <summary>When the live shortcuts do not work.</summary>
    public string Note => Loc.Get("Shell.Shortcuts.Note");
#pragma warning restore CA1822

    /// <summary>Closes the screen.</summary>
    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();

    /// <summary>A menu text without its access key mark and without the dots of "opens something".</summary>
    internal static string Plain(string key) => Loc.Get(key).Replace("_", string.Empty, StringComparison.Ordinal).TrimEnd('…', '.');

    private static ShortcutRow Row(string keys, string key) => new(keys, Plain(key));
}

/// <summary>The About screen (Help menu): name, version, licence and where the source code is.</summary>
public sealed partial class AboutViewModel : IScreenViewModel, IScreenSize
{
    /// <summary>Where the source code is.</summary>
    public const string SourceUrl = "https://github.com/nielsverhoeven/PresenterForChurch";

    /// <inheritdoc />
    public event Action? CloseRequested;

    /// <inheritdoc />
    public double ScreenWidth => 560;

    /// <inheritdoc />
    public double ScreenHeight => 420;

#pragma warning disable CA1822 // bound from XAML: must be instance members
    /// <summary>The version of this build.</summary>
    public string Version => Loc.Format("Shell.About.Version", VersionNumber());

    /// <summary>The address of the source code.</summary>
    public string Source => SourceUrl;
#pragma warning restore CA1822

    /// <summary>Closes the screen.</summary>
    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();

    /// <summary>The version of the application without the commit that the build adds after a plus sign.</summary>
    internal static string VersionNumber()
    {
        Assembly assembly = typeof(AboutViewModel).Assembly;
        string? version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? assembly.GetName().Version?.ToString();
        return string.IsNullOrEmpty(version) ? "0" : version.Split('+')[0];
    }
}
