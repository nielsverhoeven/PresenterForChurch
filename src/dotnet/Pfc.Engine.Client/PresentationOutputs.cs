// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Show;

namespace Pfc.Engine.Client;

/// <summary>Options of <see cref="PresentationOutputs.StartAsync"/>.</summary>
public sealed record PresentationOutputsOptions
{
    /// <summary>Which outputs the default plan contains.</summary>
    public OutputPlanOptions Plan { get; init; } = new();

    /// <summary>Engine supervision.</summary>
    public EngineSupervisorOptions Supervisor { get; init; } = new();

    /// <summary>Gateway start-up.</summary>
    public NdiGatewayHostOptions Gateways { get; init; } = new();

    /// <summary>Start one gateway per NDI output (false: only the engine and the rings).</summary>
    public bool StartGateways { get; init; } = true;

    /// <summary>Extra font folders for themes.</summary>
    public IReadOnlyList<string> FontDirs { get; init; } = [];

    /// <summary>Parent folder of the per-run ring folder; null = <c>/dev/shm</c> on Linux, else the temp folder.</summary>
    public string? RingParent { get; init; }

    /// <summary>Receives engine and gateway log lines.</summary>
    public Action<string>? Log { get; init; }
}

/// <summary>
/// Everything a host needs for the output side: the ring folder, the output plan, the supervised engine and the NDI
/// gateways. Typical use (see AGENTS.md): <c>await PresentationOutputs.StartAsync(...)</c>, then
/// <c>outputs.Connect(showController, themes)</c>, <c>outputs.OpenPreview(OutputPlan.Ids.PreviewAudience)</c> for the UI,
/// and <c>await outputs.DisposeAsync()</c> at exit.
/// </summary>
public sealed class PresentationOutputs : IAsyncDisposable
{
    private readonly RingDirectory _rings;
    private readonly List<IDisposable> _owned = [];
    private readonly PresentationOutputsOptions _options;
    private readonly SemaphoreSlim _applyGate = new(1, 1);

    private PresentationOutputs(RingDirectory rings, OutputPlan plan, EngineSupervisor engine, NdiGatewayHost? gateways, PresentationOutputsOptions options)
    {
        _rings = rings;
        Plan = plan;
        Engine = engine;
        Gateways = gateways;
        _options = options;
    }

    /// <summary>The outputs that run (replaced by <see cref="ApplyPlanAsync"/>).</summary>
    public OutputPlan Plan { get; private set; }

    /// <summary>The supervised engine: state, per-output status, events.</summary>
    public EngineSupervisor Engine { get; }

    /// <summary>The NDI gateways, or null when not started or no NDI source was ever on (made by <see cref="ApplyPlanAsync"/> when the first one is switched on).</summary>
    public NdiGatewayHost? Gateways { get; private set; }

    /// <summary>Raised when <see cref="Gateways"/> was made after the start (status events come from it).</summary>
    public event Action? GatewaysReplaced;

    /// <summary>Starts the engine (restarted automatically when it dies) and, optionally, the gateways. Returns when the engine runs or failed to start (check <see cref="EngineSupervisor.State"/>).</summary>
    public static async Task<PresentationOutputs> StartAsync(PresentationOutputsOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new PresentationOutputsOptions();
        Action<string>? log = options.Log;
        var rings = RingDirectory.Create(options.RingParent);
        OutputPlan plan = OutputPlan.CreateDefault(rings, options.Plan);
        EngineSupervisorOptions sup = options.Supervisor with
        {
            Client = options.Supervisor.Client.Log is null ? options.Supervisor.Client with { Log = log is null ? null : l => log($"[engine] {l}") } : options.Supervisor.Client,
        };
        var engine = new EngineSupervisor(sup);
        NdiGatewayHost? gateways = null;
        try
        {
            await engine.ConfigureAsync(plan.Outputs, options.FontDirs).ConfigureAwait(false);
            await engine.StartAsync(cancellationToken).ConfigureAwait(false);
            if (options.StartGateways && plan.NdiOutputs.Any())
            {
                gateways = NdiGatewayHost.FromPlan(plan, options.Gateways.Log is null ? options.Gateways with { Log = log } : options.Gateways);
                gateways.Start();
            }
        }
        catch
        {
            await engine.DisposeAsync().ConfigureAwait(false);
            if (gateways is not null)
            {
                await gateways.DisposeAsync().ConfigureAwait(false);
            }

            rings.Dispose();
            throw;
        }

        return new PresentationOutputs(rings, plan, engine, gateways, options);
    }

    /// <summary>
    /// Changes the set of outputs while running: the engine is reconfigured (screen windows on/off, other monitors) and
    /// the gateways of the NDI sources that changed are started, stopped or restarted; the others keep sending. Preview rings keep their paths.
    /// </summary>
    public async Task ApplyPlanAsync(OutputPlanOptions planOptions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(planOptions);
        await _applyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            OutputPlan next = OutputPlan.CreateDefault(_rings, planOptions);
            Plan = next;
            try
            {
                await Engine.ConfigureAsync(next.Outputs, _options.FontDirs).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or InvalidOperationException)
            {
                // The engine went away just now. The supervisor kept the new outputs and hands them to the next engine, so
                // the change is not lost; the gateways are separate programs and must follow it too.
                _options.Log?.Invoke($"the engine did not take the new outputs, it gets them after its restart: {e.Message}");
            }

            if (!_options.StartGateways)
            {
                return;
            }

            if (Gateways is { } running)
            {
                await running.UpdateAsync(next).ConfigureAwait(false);
            }
            else if (next.NdiOutputs.Any())
            {
                NdiGatewayHost fresh = NdiGatewayHost.FromPlan(next, _options.Gateways.Log is null ? _options.Gateways with { Log = _options.Log } : _options.Gateways);
                Gateways = fresh;
                GatewaysReplaced?.Invoke();
                fresh.Start();
            }
        }
        finally
        {
            _applyGate.Release();
        }
    }

    /// <summary>Connects a show controller: every state change becomes a scene on all outputs. Disposed with this object.</summary>
    public ShowEngineBridge Connect(ShowController show, Func<long?, Theme> themes, SceneOptions? sceneOptions = null, BridgeOptions? bridgeOptions = null)
    {
        var bridge = new ShowEngineBridge(show, Engine, themes, sceneOptions, bridgeOptions);
        lock (_owned)
        {
            _owned.Add(bridge);
        }

        bridge.Start();
        return bridge;
    }

    /// <summary>A feed for the preview ring of an output id (<see cref="OutputPlan.Ids"/>). Disposed with this object.</summary>
    public PreviewFeed OpenPreview(string outputId)
    {
        OutputDefinition o = Plan.Find(outputId) ?? throw new ArgumentException($"Unknown output '{outputId}'.", nameof(outputId));
        if (o.Target is not PreviewTarget p)
        {
            throw new ArgumentException($"Output '{outputId}' is not a preview ring.", nameof(outputId));
        }

        var feed = new PreviewFeed(p.RingPath);
        lock (_owned)
        {
            _owned.Add(feed);
        }

        return feed;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        lock (_owned)
        {
            foreach (IDisposable d in _owned)
            {
                d.Dispose();
            }

            _owned.Clear();
        }

        if (Gateways is not null)
        {
            await Gateways.DisposeAsync().ConfigureAwait(false);
        }

        await Engine.DisposeAsync().ConfigureAwait(false);
        _rings.Dispose();
    }
}
