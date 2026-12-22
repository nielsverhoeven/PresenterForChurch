// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Show;
using Pfc.Storage;

namespace Pfc.Desktop.Hosting;

/// <summary>
/// Everything the operator UI talks to. The integrated app supplies an implementation backed by the engine and the server;
/// <see cref="NullAppHost"/> runs stand-alone (no previews, no outputs, no remotes).
/// </summary>
public interface IAppHost : IAsyncDisposable
{
    /// <summary>The single source of truth for what is live (G-6). Owned by the host.</summary>
    ShowController Show { get; }

    /// <summary>The library. Owned by the host.</summary>
    LibraryDatabase Library { get; }

    /// <summary>Preview pictures for the Live panel.</summary>
    IPreviewSource Preview { get; }

    /// <summary>Outputs and their state.</summary>
    IOutputHost Outputs { get; }

    /// <summary>Remote control.</summary>
    IRemoteHost Remote { get; }

    /// <summary>Library sync with a central server.</summary>
    ISyncHost Sync => NullSyncHost.Instance;
}

/// <summary>Command-line and environment options of the desktop app.</summary>
/// <param name="LibraryPath">Explicit library path (<c>--library</c> or <c>PFC_LIBRARY</c>), or null for the per-user default.</param>
/// <param name="NoEngine">True for <c>--no-engine</c>: run stand-alone.</param>
/// <param name="Bind">IPv4 address of the remote server (<c>--bind</c>), or null for the stored setting / first LAN card.</param>
/// <param name="Port">Port of the remote server (<c>--port</c>), or null.</param>
/// <param name="AudienceWindowed">Open the audience screen as a normal window (<c>--audience-windowed</c>; debugging, virtual displays).</param>
/// <param name="Demo">Seed the library with the invented demo songs, Bible and service when it has none (<c>--demo</c>).</param>
public sealed record DesktopOptions(string? LibraryPath = null, bool NoEngine = false, string? Bind = null, int? Port = null, bool AudienceWindowed = false, bool Demo = false);

/// <summary>A host that wants to know when the operator changed the themes (it then refreshes its in-memory copy).</summary>
public interface IThemeAwareHost
{
    /// <summary>Called after a theme was saved, copied, made default or deleted.</summary>
    Task ThemesChangedAsync();
}

/// <summary>Creates the host. The integration step supplies the real factory; <see cref="DesktopBootstrap.StandaloneFactory"/> is the default.</summary>
public delegate Task<IAppHost> AppHostFactory(DesktopOptions options, CancellationToken cancellationToken);
