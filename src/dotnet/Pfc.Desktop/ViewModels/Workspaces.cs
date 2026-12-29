// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Desktop.ViewModels;

/// <summary>
/// The workspaces of the main window (<c>design/07-ui-refresh.md</c>, principle 5). The design calls this enum "Workspace";
/// it is named <c>WorkspaceKind</c> because <see cref="MainViewModel.Workspace"/> already is the open service.
/// </summary>
public enum WorkspaceKind
{
    /// <summary>Show: the slides of the selected item, click = live.</summary>
    Show,

    /// <summary>Edit: the song editor and the themes.</summary>
    Edit,

    /// <summary>Bible: look up a passage.</summary>
    Bible,
}

/// <summary>The pages of the settings window.</summary>
public enum SettingsPage
{
    /// <summary>Language, preview mode, stop at end.</summary>
    General,

    /// <summary>Transition, section colours, logo.</summary>
    Slides,

    /// <summary>Audience screen, NDI names, state per output.</summary>
    Outputs,

    /// <summary>Pair, devices, revoke.</summary>
    Phones,

    /// <summary>Songs, services, Bible.</summary>
    Import,

    /// <summary>The link with the central library server and the sync.</summary>
    Central,

    /// <summary>Claude and other AI tools: allow, live control, connect.</summary>
    AiTools,

    /// <summary>Licence and usage report.</summary>
    Ccli,

    /// <summary>The log folder.</summary>
    Logs,
}

/// <summary>What the shell needs to know about a workspace.</summary>
public interface IWorkspaceViewModel
{
    /// <summary>Which workspace this is.</summary>
    WorkspaceKind Kind { get; }

    /// <summary>
    /// A constant: true once the workspace is built. The tool bar, the menu and Ctrl+1 to Ctrl+3 leave out a workspace that is not
    /// available, so the package that builds it only changes this value in its own file.
    /// </summary>
    bool IsAvailable { get; }
}

/// <summary>The Show workspace: the slide grid of the main window. Always available.</summary>
public sealed class ShowWorkspaceViewModel : IWorkspaceViewModel
{
    /// <inheritdoc />
    public WorkspaceKind Kind => WorkspaceKind.Show;

    /// <inheritdoc />
    public bool IsAvailable => true;
}
