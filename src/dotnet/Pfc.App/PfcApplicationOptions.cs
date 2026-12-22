// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using Pfc.Server;
using Pfc.Storage;

namespace Pfc.App;

/// <summary>Settings of <see cref="PfcApplication.StartAsync"/>.</summary>
public sealed record PfcApplicationOptions
{
    /// <summary>Library file; null = the per-user default. Ignored when <see cref="ExistingLibrary"/> is set.</summary>
    public string? LibraryPath { get; init; }

    /// <summary>An already opened library (the application then does not dispose it).</summary>
    public LibraryDatabase? ExistingLibrary { get; init; }

    /// <summary>Start the engine, the NDI gateways and the preview rings.</summary>
    public bool EnableEngine { get; init; } = true;

    /// <summary>Start the remote-control server.</summary>
    public bool EnableRemote { get; init; } = true;

    /// <summary>Offer library sync with a central server, and run it at start-up when the operator switched that on.</summary>
    public bool EnableSync { get; init; } = true;

    /// <summary>Transport of the sync calls, for tests; null = the normal network. Not disposed by the application.</summary>
    public HttpMessageHandler? SyncHttpHandler { get; init; }

    /// <summary>Load the service that was open last (or the newest one) into the show controller.</summary>
    public bool LoadLastService { get; init; } = true;

    /// <summary>Overrides the output settings stored in the library (tests).</summary>
    public AppOutputSettings? OutputSettings { get; init; }

    /// <summary>Open the audience screen as a normal window (debugging, virtual displays).</summary>
    public bool AudienceScreenWindowed { get; init; }

    /// <summary>Explicit engine binary; null = <see cref="Pfc.Engine.Client.BinaryLocator"/>.</summary>
    public string? EnginePath { get; init; }

    /// <summary>Explicit gateway binary; null = <see cref="Pfc.Engine.Client.BinaryLocator"/>.</summary>
    public string? GatewayPath { get; init; }

    /// <summary>The gateways read the rings but do not load NDI (tests, machines without NDI).</summary>
    public bool GatewayDryRun { get; init; }

    /// <summary>Start the NDI gateways (false: only engine and previews).</summary>
    public bool StartGateways { get; init; } = true;

    /// <summary>Parent folder of the per-run ring folder; null = default.</summary>
    public string? RingParent { get; init; }

    /// <summary>Extra font folders for themes.</summary>
    public IReadOnlyList<string> FontDirs { get; init; } = [];

    /// <summary>Address the remote server listens on. Null = the stored setting, else the first operational LAN interface.</summary>
    public IPAddress? BindAddress { get; init; }

    /// <summary>Port; null = the stored setting, else 47800. 0 picks a free port (tests).</summary>
    public int? Port { get; init; }

    /// <summary>Advertise <c>_pfc._tcp</c> via mDNS.</summary>
    public bool AdvertiseMdns { get; init; } = true;

    /// <summary>Folder for the server certificate; null = <c>server</c> next to the library file.</summary>
    public string? ServerDataDirectory { get; init; }

    /// <summary>Display name of this instance.</summary>
    public string ServerName { get; init; } = "Presenter for Church";

    /// <summary>
    /// Operator confirmation for every new device (see <c>PairingManager</c>). Mandatory: without it the server refuses to open
    /// pairing unless <see cref="AllowUnapprovedPairing"/> is set. The desktop app and the headless host always set it.
    /// </summary>
    public Func<PairingRequest, CancellationToken, ValueTask<bool>>? PairingApprover { get; init; }

    /// <summary>
    /// Explicit opt-in to pair without any operator confirmation (<c>pfc-host --approve-all</c>, tests). Never set by the desktop app.
    /// </summary>
    public bool AllowUnapprovedPairing { get; init; }

    /// <summary>TESTING ONLY: a fixed pairing code (see <see cref="RemoteServerOptions.FixedPairingCode"/>).</summary>
    public string? FixedPairingCode { get; init; }

    /// <summary>Receives log lines of the engine, the gateways and the application.</summary>
    public Action<string>? Log { get; init; }
}
