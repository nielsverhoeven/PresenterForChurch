// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Net;
using Pfc.Engine.Client;
using Pfc.Engine.V1;

namespace Pfc.App;

/// <summary>Health of an output (status colours of design 03).</summary>
public enum AppOutputState
{
    /// <summary>Not running, or running without receivers (grey).</summary>
    Off,

    /// <summary>Running; for NDI at least one receiver (green).</summary>
    Ok,

    /// <summary>Starting, degraded or the NDI runtime is missing (orange).</summary>
    Warning,

    /// <summary>Failed (red).</summary>
    Error,
}

/// <summary>One output as the UI shows it.</summary>
public sealed record AppOutput(string Id, string Name, bool IsNdi, string Profile, int Width, int Height, double FrameRate, AppOutputState State, uint Receivers, string? Message);

/// <summary>NDI summary.</summary>
public sealed record AppNdiStatus(bool RuntimeAvailable, int SourceCount, int ReceiverCount, string? Message);

/// <summary>The engine process.</summary>
public sealed record AppEngineStatus(SupervisorState State, string? Message, string? Version);

/// <summary>The remote-control server.</summary>
/// <param name="Running">True when listening.</param>
/// <param name="Endpoint">The bound address and port.</param>
/// <param name="Message">Why it does not run (or a warning), or null.</param>
/// <param name="ConnectedClients">Connected remote devices.</param>
public sealed record AppRemoteStatus(bool Running, IPEndPoint? Endpoint, string? Message, int ConnectedClients);

/// <summary>Everything the UI needs to show about the application's moving parts.</summary>
public sealed record AppStatus(AppEngineStatus Engine, IReadOnlyList<AppOutput> Outputs, AppNdiStatus Ndi, AppRemoteStatus Remote)
{
    /// <summary>Text that changes whenever something visible changed (used to suppress duplicate notifications).</summary>
    public string Signature => string.Create(CultureInfo.InvariantCulture,
        $"{Engine.State}|{Engine.Message}|{string.Join(';', Outputs.Select(o => $"{o.Id}:{o.Name}:{o.State}:{o.Receivers}:{o.Message}"))}|{Ndi.RuntimeAvailable}|{Ndi.SourceCount}|{Ndi.ReceiverCount}|{Ndi.Message}|{Remote.Running}|{Remote.Endpoint}|{Remote.Message}|{Remote.ConnectedClients}");
}

internal static class StatusBuilder
{
    public const string NdiRuntimeHint = "The NDI runtime is not installed, so nothing is sent over the network. Download NDI Tools (free) from https://ndi.video/tools/ and restart Presenter for Church.";

    public const string EngineMissingHint = "Build it with 'cargo build --release -p pfc-engine' in src/native, or reinstall Presenter for Church.";

    public static AppStatus Build(
        OutputPlan plan,
        EngineSupervisor? engine,
        NdiGatewayHost? gateways,
        string? engineProblem,
        AppRemoteStatus remote)
    {
        SupervisorState state = engine?.State ?? SupervisorState.Failed;
        string? engineMessage = engineProblem ?? (state == SupervisorState.Failed ? engine?.FailureMessage : null);
        IReadOnlyList<OutputStatusInfo> engineOutputs = engine?.Outputs ?? [];
        IReadOnlyList<GatewayStatus> gatewayStatuses = gateways?.Statuses ?? [];

        var outputs = new List<AppOutput>();
        foreach (OutputDefinition def in plan.Outputs)
        {
            if (def.Target is PreviewTarget)
            {
                continue;
            }

            bool ndi = def.Target is NdiTarget;
            OutputStatusInfo? es = engineOutputs.FirstOrDefault(o => o.OutputId == def.Id);
            GatewayStatus? gs = ndi ? gatewayStatuses.FirstOrDefault(g => g.Name == ((NdiTarget)def.Target).SourceName) : null;
            (AppOutputState outState, string? message) = Classify(ndi, state, engineMessage, es, gs, gateways is not null);
            outputs.Add(new AppOutput(def.Id, def.Name, ndi, def.Profile.ToString(), def.Width, def.Height, def.Fps.AsDouble, outState, es?.Receivers ?? 0, message));
        }

        bool runtimeMissing = gatewayStatuses.Any(g => g.State == GatewayState.RuntimeMissing);
        string? ndiMessage = runtimeMissing ? NdiRuntimeHint : null;
        int sources = outputs.Count(o => o.IsNdi && (o.State is AppOutputState.Ok or AppOutputState.Off) && gatewayStatuses.Any(g => g.Name == o.Name && g.State == GatewayState.Running));
        int receivers = outputs.Where(o => o.IsNdi && o.State == AppOutputState.Ok).Sum(o => (int)o.Receivers);
        return new AppStatus(new AppEngineStatus(state, engineMessage, engine?.EngineVersion), outputs, new AppNdiStatus(!runtimeMissing, sources, receivers, ndiMessage), remote);
    }

    private static (AppOutputState, string?) Classify(bool ndi, SupervisorState state, string? engineMessage, OutputStatusInfo? es, GatewayStatus? gs, bool hasGateways)
    {
        if (state == SupervisorState.Failed)
        {
            return (AppOutputState.Error, engineMessage ?? "The engine is not running.");
        }

        if (state is SupervisorState.Starting or SupervisorState.Restarting)
        {
            return (AppOutputState.Warning, state == SupervisorState.Restarting ? "The engine is restarting." : "The engine is starting.");
        }

        if (es is null)
        {
            return (AppOutputState.Warning, "Waiting for the engine.");
        }

        switch (es.State)
        {
            case Pfc.Engine.V1.OutputState.Failed:
                return (AppOutputState.Error, string.IsNullOrEmpty(es.Message) ? "The output failed." : es.Message);
            case Pfc.Engine.V1.OutputState.Starting:
                return (AppOutputState.Warning, "Starting.");
            case Pfc.Engine.V1.OutputState.Stopped:
                return (AppOutputState.Off, null);
        }

        if (!ndi)
        {
            return (AppOutputState.Ok, null);
        }

        if (!hasGateways)
        {
            return (AppOutputState.Off, "The NDI gateway is not started.");
        }

        return gs?.State switch
        {
            GatewayState.Running => es.Receivers >= 1 ? (AppOutputState.Ok, null) : (AppOutputState.Off, "No receivers."),
            GatewayState.RuntimeMissing => (AppOutputState.Warning, "NDI runtime not installed"),
            GatewayState.Failed => (AppOutputState.Error, "NDI gateway failed: " + gs.Message),
            GatewayState.Restarting => (AppOutputState.Warning, "The NDI gateway is restarting."),
            _ => (AppOutputState.Warning, "The NDI gateway is starting."),
        };
    }
}
