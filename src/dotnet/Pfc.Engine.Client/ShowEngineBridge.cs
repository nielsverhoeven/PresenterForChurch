// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;
using Pfc.Show;
using EngineV1 = Pfc.Engine.V1;

namespace Pfc.Engine.Client;

/// <summary>Options of <see cref="ShowEngineBridge"/>.</summary>
public sealed record BridgeOptions
{
    /// <summary>Fade (default) or cut when the slide or the background changes.</summary>
    public bool FadeSlideChanges { get; init; } = true;

    /// <summary>Length of the fade in milliseconds.</summary>
    public uint FadeMilliseconds { get; init; } = 150;

    /// <summary>Send <c>Prewarm</c> hints for the neighbouring slides.</summary>
    public bool Prewarm { get; init; } = true;

    /// <summary>How many slides after the live one are prewarmed.</summary>
    public int PrewarmNext { get; init; } = 2;

    /// <summary>How many slides before the live one are prewarmed.</summary>
    public int PrewarmPrevious { get; init; } = 1;
}

/// <summary>
/// Connects a <see cref="ShowController"/> to a scene sink (the engine): every state change becomes a scene, unless the
/// scene content is the same as the last one sent (the sequence number is not compared). Boundary rule G-5: the
/// <c>StateChanged</c> handler does no I/O; building and mapping a scene is a few microseconds of CPU, and the sink
/// only enqueues. Hints for the neighbouring slides are computed on a background thread.
/// </summary>
public sealed class ShowEngineBridge : IDisposable
{
    private readonly ShowController _show;
    private readonly ISceneSink _sink;
    private readonly Func<long?, Theme> _themes;
    private readonly SceneOptions _sceneOptions;
    private readonly BridgeOptions _options;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _prewarmSignal = new(0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _prewarmTask;
    private EngineV1.Scene? _last;
    private ShowState? _prewarmState;
    private long _lastSeq = long.MinValue;
    private long _sent;
    private long _suppressed;
    private bool _started;
    private int _disposed;

    /// <summary>Creates the bridge; call <see cref="Start"/> to connect.</summary>
    /// <param name="show">The show controller.</param>
    /// <param name="sink">The engine (supervisor or client).</param>
    /// <param name="themes">Resolves a theme id (null = default theme), as for <see cref="SceneBuilder.Build"/>.</param>
    /// <param name="sceneOptions">Logo path and stage options.</param>
    /// <param name="options">Transition and prewarm settings.</param>
    public ShowEngineBridge(ShowController show, ISceneSink sink, Func<long?, Theme> themes, SceneOptions? sceneOptions = null, BridgeOptions? options = null)
    {
        _show = show ?? throw new ArgumentNullException(nameof(show));
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _themes = themes ?? throw new ArgumentNullException(nameof(themes));
        _sceneOptions = sceneOptions ?? new SceneOptions();
        _options = options ?? new BridgeOptions();
        _prewarmTask = Task.Run(PrewarmLoopAsync, CancellationToken.None);
    }

    /// <summary>Scenes sent to the sink.</summary>
    public long ScenesSent => Interlocked.Read(ref _sent);

    /// <summary>State changes that produced the same scene as before and were not sent.</summary>
    public long ScenesSuppressed => Interlocked.Read(ref _suppressed);

    /// <summary>Subscribes to the controller and sends the current state.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_started)
            {
                return;
            }

            _started = true;
        }

        _show.StateChanged += OnStateChanged;
        OnStateChanged(_show.State);
    }

    /// <summary>Forgets the last scene, so the current state is sent even if unchanged (after the sink was replaced).</summary>
    public void ForceResend()
    {
        // The state is read inside the gate, in the same ordering as every other send: a newer state that arrives
        // meanwhile can never be overwritten by this older one.
        Send(null, force: true);
    }

    private void OnStateChanged(ShowState state) => Send(state, force: false);

    /// <summary>
    /// The only path to the sink. Under one lock: drop a state older than the last one sent, build the scene, skip an
    /// unchanged one, send. Building inside the lock costs microseconds and gives the guarantee that scenes reach the
    /// sink in <see cref="ShowState.Seq"/> order.
    /// </summary>
    private void Send(ShowState? stateOrNull, bool force)
    {
        ShowState state;
        lock (_gate)
        {
            state = stateOrNull ?? _show.State;
            if (state.Seq < _lastSeq)
            {
                Interlocked.Increment(ref _suppressed);
                return;
            }

            EngineV1.Scene scene = SceneMapper.Map(SceneBuilder.Build(state, _themes, _sceneOptions));
            if (!force && _last is not null && _last.Equals(scene))
            {
                _lastSeq = state.Seq;
                Interlocked.Increment(ref _suppressed);
                return;
            }

            EngineV1.Transition transition = force ? new EngineV1.Transition { Kind = EngineV1.Transition.Types.Kind.Cut } : ChooseTransition(_last, scene);
            _last = scene;
            _lastSeq = state.Seq;
            _sink.SetScene(scene, transition);
            Interlocked.Increment(ref _sent);
        }

        if (_options.Prewarm)
        {
            Volatile.Write(ref _prewarmState, state);
            _prewarmSignal.Release();
        }
    }

    private EngineV1.Transition ChooseTransition(EngineV1.Scene? previous, EngineV1.Scene next)
    {
        var cut = new EngineV1.Transition { Kind = EngineV1.Transition.Types.Kind.Cut };
        if (!_options.FadeSlideChanges || _options.FadeMilliseconds == 0 || previous is null || next.Blank)
        {
            return cut;
        }

        bool slideChanged = !Equals(previous.Slide, next.Slide) || !Equals(previous.StreamSlide, next.StreamSlide) || !Equals(previous.Background, next.Background) || previous.Blank != next.Blank;
        return slideChanged
            ? new EngineV1.Transition { Kind = EngineV1.Transition.Types.Kind.Fade, DurationMs = _options.FadeMilliseconds }
            : cut;
    }

    private async Task PrewarmLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                await _prewarmSignal.WaitAsync(_cts.Token).ConfigureAwait(false);
                // Latest wins: drain extra signals, then work on the newest state only.
                while (_prewarmSignal.Wait(0))
                {
                }

                ShowState? state = Interlocked.Exchange(ref _prewarmState, null);
                if (state is null)
                {
                    continue;
                }

                List<EngineV1.Scene> scenes = BuildPrewarmScenes(state);
                if (scenes.Count > 0 && !_cts.IsCancellationRequested)
                {
                    _sink.Prewarm(scenes);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Disposed.
        }
    }

    private List<EngineV1.Scene> BuildPrewarmScenes(ShowState state)
    {
        CompiledService? service = _show.Service;
        if (service is null)
        {
            return [];
        }

        var flat = new List<(CompiledServiceItem Item, int Index)>();
        foreach (CompiledServiceItem item in service.Items)
        {
            for (int i = 0; i < item.Slides.Count; i++)
            {
                flat.Add((item, i));
            }
        }

        int live = state.Live is { } l ? flat.FindIndex(f => f.Item.ItemId == l.ItemId && f.Index == l.Index) : -1;
        int firstNext;
        if (live >= 0)
        {
            firstNext = live + 1;
        }
        else if (state.Next is { } n)
        {
            firstNext = flat.FindIndex(f => f.Item.ItemId == n.ItemId && f.Index == n.Index);
        }
        else
        {
            return [];
        }

        var targets = new List<int>();
        for (int i = 0; i < _options.PrewarmNext && firstNext >= 0 && firstNext + i < flat.Count; i++)
        {
            targets.Add(firstNext + i);
        }

        for (int i = 1; i <= _options.PrewarmPrevious && live - i >= 0; i++)
        {
            targets.Add(live - i);
        }

        var scenes = new List<EngineV1.Scene>(targets.Count);
        foreach (int t in targets)
        {
            SlideRef liveRef = Ref(flat[t]);
            SlideRef? nextRef = t + 1 < flat.Count ? Ref(flat[t + 1]) : null;
            int afterStage = t + 1 + (liveRef.Slide.Views?.Stage.StepsLeft ?? 0);
            SlideRef? stageNextRef = afterStage < flat.Count ? Ref(flat[afterStage]) : null;
            // LiveTheme = null: a slide that goes live next is snapshotted with the theme as it is then.
            ShowState hypothetical = state with { Live = liveRef, LiveTheme = null, Next = nextRef, StageNext = stageNextRef, Blank = false };
            scenes.Add(SceneMapper.Map(SceneBuilder.Build(hypothetical, _themes, _sceneOptions)));
        }

        return scenes;
    }

    private static SlideRef Ref((CompiledServiceItem Item, int Index) f) =>
        new(f.Item.ItemId, f.Item.Title, f.Item.Kind, f.Index, f.Item.Slides.Count, f.Item.Slides[f.Index], f.Item.ThemeId);

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _show.StateChanged -= OnStateChanged;
        _cts.Cancel();
        try
        {
            _prewarmTask.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // Cancelled.
        }

        _cts.Dispose();
        _prewarmSignal.Dispose();
    }
}
