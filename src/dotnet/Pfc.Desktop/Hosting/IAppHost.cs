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
}

/// <summary>Command-line and environment options of the desktop app.</summary>
/// <param name="LibraryPath">Explicit library path (<c>--library</c> or <c>PFC_LIBRARY</c>), or null for the per-user default.</param>
/// <param name="NoEngine">True for <c>--no-engine</c>: run stand-alone.</param>
public sealed record DesktopOptions(string? LibraryPath = null, bool NoEngine = false);

/// <summary>Creates the host. The integration step supplies the real factory; <see cref="DesktopBootstrap.StandaloneFactory"/> is the default.</summary>
public delegate Task<IAppHost> AppHostFactory(DesktopOptions options, CancellationToken cancellationToken);
