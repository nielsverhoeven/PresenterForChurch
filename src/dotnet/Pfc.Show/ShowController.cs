// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Concurrent;
using System.Threading.Channels;
using Pfc.Domain;

namespace Pfc.Show;

/// <summary>
/// The single source of truth for what is live (boundary rule G-6). Every change — from the operator UI, a remote, or
/// the REST API — goes through <see cref="Execute"/>. It is synchronous, does no I/O and takes microseconds; the
/// state is an immutable snapshot that can be read lock-free through <see cref="State"/>.
/// </summary>
/// <remarks>
/// Behaviour decisions (also covered by tests):
/// <list type="bullet">
/// <item>Putting a slide live (next, prev, goto, jump, take) clears Blank and Logo: the operator expects the audience to see the slide they just chose.</item>
/// <item><see cref="OutputClear"/> of the slide layer keeps the navigation position, so the next <see cref="SlideNext"/> continues after it.</item>
/// <item>Clear <see cref="ClearLayer.All"/> clears slide, lower third, announcement, message and logo; Blank and the stage message are explicit states and stay.</item>
/// <item>The theme of the live slide is snapshotted into <see cref="ShowState.LiveTheme"/> when the slide goes live (see <see cref="ShowOptions.ThemeResolver"/>). Editing or deleting a theme never changes what is live, "Clear text" keeps the background of the last slide, Clear All resets it.</item>
/// <item>Section jumps (1–9, R, B) act on the item selected in the grid; jumping makes that item live.</item>
/// <item><see cref="ServiceLoad"/> and <see cref="ServiceUpdate"/> never change the live slide; after loading, next starts at the selected (first) item.</item>
/// <item>When the live item is removed by an update, next continues with the item that followed it, prev with the one before that position.</item>
/// <item>Items without slides are skipped by next/prev.</item>
/// </list>
/// </remarks>
public sealed class ShowController : IDisposable, IObservable<ShowState>
{
    private readonly object _lock = new();
    private readonly TimeProvider _time;
    private readonly IShowUsageSink? _usageSink;
    private readonly Channel<SongUsage>? _usage;
    private readonly Task? _usageTask;
    private readonly Action<Exception>? _onHandlerError;
    private readonly Func<long?, Theme>? _themes;
    private readonly ConcurrentQueue<ShowState> _pending = new();
    private int _draining;
    private bool _disposed;

    private volatile ShowState _state = new();
    private CompiledService? _service;
    private Dictionary<string, int> _ordinals = [];
    private string? _cursorItem;
    private int _cursorSlide;
    private int? _orphanAnchor;

    // The place in the service that was reached when its item was taken out of the service (the item may be put back).
    private (string Item, int Slide, Slide? Shown)? _orphaned;

    // The place that was reached in the service that was open before this one (the operator may come back to it), with
    // the items that came after it: when the item itself is gone by then, the show carries on at the first of those.
    // Known tells whether anything of that service is still there (then the end was reached, not a new service).
    private (long ServiceId, string Item, int Slide, Slide? Shown, IReadOnlyList<string> After, IReadOnlyList<string> Before)? _left;
    private bool _stopAtEnd;
    private long _loggedServiceId = long.MinValue;
    private HashSet<long> _logged = [];

    /// <summary>
    /// The slide at the cursor as it was when it went live. A song can be divided again under it (another number of lines on an
    /// output), more than once; the place is always worked out from what was really shown, never from an earlier result.
    /// </summary>
    private Slide? _cursorShown;

    /// <summary>True when the slide at the cursor holds lines that were not shown yet: "next" shows it, rather than skipping them.</summary>
    private bool _cursorUnfinished;

    /// <summary>Creates a controller.</summary>
    /// <param name="options">Behaviour options.</param>
    /// <param name="usageSink">Receives CCLI usage records on a background thread; may be null.</param>
    /// <param name="timeProvider">Clock for usage records.</param>
    /// <param name="onHandlerError">Called when a <see cref="StateChanged"/> handler throws; the exception is otherwise swallowed.</param>
    public ShowController(ShowOptions? options = null, IShowUsageSink? usageSink = null, TimeProvider? timeProvider = null, Action<Exception>? onHandlerError = null)
    {
        _time = timeProvider ?? TimeProvider.System;
        _stopAtEnd = options?.StopAtEndOfItem ?? false;
        _themes = options?.ThemeResolver;
        _state = _state with { StopAtEndOfItem = _stopAtEnd };
        _usageSink = usageSink;
        _onHandlerError = onHandlerError;
        if (usageSink is not null)
        {
            _usage = Channel.CreateUnbounded<SongUsage>(new UnboundedChannelOptions { SingleReader = true });
            _usageTask = Task.Run(PumpUsageAsync);
        }
    }

    /// <summary>The current state snapshot (lock-free).</summary>
    public ShowState State => _state;

    /// <summary>The loaded service with its slides, or null.</summary>
    public CompiledService? Service
    {
        get { lock (_lock) { return _service; } }
    }

    /// <summary>Raised after every state change, outside the lock, in order, on the thread that issued the command. Handlers must be fast.</summary>
    public event Action<ShowState>? StateChanged;

    /// <summary>The one entry point for everything that changes what is live.</summary>
    public CommandResult Execute(ShowCommand command, CommandOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(command);
        CommandResult result;
        bool published = false;
        lock (_lock)
        {
            Outcome o = Handle(command);
            if (o.Candidate is { } cand)
            {
                ShowState committed = cand with
                {
                    Seq = _state.Seq + 1,
                    LastOrigin = origin,
                    Next = ComputeNextRef(cand.SelectedItemId),
                    StageNext = cand.Live is null ? null : ComputeNextRef(cand.SelectedItemId, SlidesKnownOnStage(cand.Live)),
                    StopAtEndOfItem = _stopAtEnd,
                };
                _state = committed;
                _pending.Enqueue(committed);
                result = new CommandResult(CommandStatus.Ok, committed.Seq, o.Message);
                published = true;
            }
            else
            {
                result = new CommandResult(o.Status, _state.Seq, o.Message);
            }
        }

        if (published)
        {
            Drain();
        }

        return result;
    }

    /// <inheritdoc />
    public IDisposable Subscribe(IObserver<ShowState> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        void Handler(ShowState s) => observer.OnNext(s);
        StateChanged += Handler;
        return new Unsubscriber(() => StateChanged -= Handler);
    }

    /// <summary>Stops the usage pump after delivering queued records.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _usage?.Writer.TryComplete();
        _usageTask?.Wait(TimeSpan.FromSeconds(5));
    }

    // ------------------------------------------------------------------ command handling (under the lock)

    private readonly record struct Outcome(CommandStatus Status, ShowState? Candidate, string? Message = null);

    private static Outcome Changed(ShowState s) => new(CommandStatus.Ok, s);

    private static Outcome No(CommandStatus status, string? message = null) => new(status, null, message);

    private Outcome Commit(ShowState candidate, string? unchangedMessage = null) =>
        candidate.Equals(_state) ? No(CommandStatus.Unchanged, unchangedMessage) : Changed(candidate);

    private Outcome Handle(ShowCommand command)
    {
        switch (command)
        {
            case SlideNext n:
                if (n.ExpectedSeq is { } en && en != _state.Seq)
                {
                    return No(CommandStatus.Conflict, "State changed since the command was issued.");
                }

                return NextTarget(_state.SelectedItemId) is var (no, ni) ? GoLive(no, ni) : No(CommandStatus.Unchanged, "End of service.");
            case SlidePrev p:
                if (p.ExpectedSeq is { } ep && ep != _state.Seq)
                {
                    return No(CommandStatus.Conflict, "State changed since the command was issued.");
                }

                return PrevTarget() is var (po, pi) ? GoLive(po, pi) : No(CommandStatus.Unchanged, "Start of service.");
            case SlideGoto g:
                if (!TryItem(g.ItemId, out int go))
                {
                    return No(CommandStatus.NotFound, "Unknown item.");
                }

                if (g.SlideIndex < 0 || g.SlideIndex >= _service!.Items[go].Slides.Count)
                {
                    return No(CommandStatus.NotFound, "Unknown slide.");
                }

                return GoLive(go, g.SlideIndex);
            case ItemGoto ig:
                if (!TryItem(ig.ItemId, out int io))
                {
                    return No(CommandStatus.NotFound, "Unknown item.");
                }

                return _service!.Items[io].Slides.Count == 0 ? No(CommandStatus.Invalid, "Item has no slides.") : GoLive(io, 0);
            case ItemSelect s:
                if (!TryItem(s.ItemId, out _))
                {
                    return No(CommandStatus.NotFound, "Unknown item.");
                }

                return Commit(_state with { SelectedItemId = s.ItemId });
            case SectionJump j:
                return SectionJumpHandler(j);
            case OutputBlank b:
                return Commit(_state with { Blank = b.On });
            case OutputLogo l:
                return Commit(_state with { Logo = l.On });
            case OutputClear c:
                return Commit(ClearLayerOf(_state, c.Layer));
            case LowerThirdShow lt:
                return string.IsNullOrWhiteSpace(lt.Title)
                    ? No(CommandStatus.Invalid, "A lower third needs a title.")
                    : Commit(_state with { LowerThird = new LowerThirdContent(lt.Title.Trim(), string.IsNullOrWhiteSpace(lt.Subtitle) ? null : lt.Subtitle.Trim()) });
            case AnnouncementShow a:
                return string.IsNullOrWhiteSpace(a.ImagePath) && string.IsNullOrWhiteSpace(a.Text)
                    ? No(CommandStatus.Invalid, "An announcement needs an image or text.")
                    : Commit(_state with { Announcement = new AnnouncementContent(NullIfBlank(a.ImagePath), NullIfBlank(a.Text)) });
            case MessageShow m:
                return string.IsNullOrWhiteSpace(m.Text)
                    ? No(CommandStatus.Invalid, "A message needs text; use OutputClear to remove it.")
                    : Commit(_state with { Message = m.Text.Trim() });
            case StageMessage sm:
                return Commit(_state with { StageMessage = NullIfBlank(sm.Text) });
            case ServiceLoad sl:
                return LoadService(sl.Service, isUpdate: false);
            case ServiceUpdate su:
                return LoadService(su.Service, isUpdate: true);
            case PreviewSelect ps:
                if (!TryItem(ps.ItemId, out int po2))
                {
                    return No(CommandStatus.NotFound, "Unknown item.");
                }

                if (ps.SlideIndex < 0 || ps.SlideIndex >= _service!.Items[po2].Slides.Count)
                {
                    return No(CommandStatus.NotFound, "Unknown slide.");
                }

                return Commit(_state with { Preview = MakeRef(_service.Items[po2], ps.SlideIndex), SelectedItemId = ps.ItemId });
            case Take:
                return TakePreview();
            case OptionsSet o:
                if (o.StopAtEndOfItem == _stopAtEnd)
                {
                    return No(CommandStatus.Unchanged);
                }

                _stopAtEnd = o.StopAtEndOfItem;
                return Changed(_state);
            default:
                return No(CommandStatus.Invalid, "Unknown command.");
        }
    }

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static ShowState ClearLayerOf(ShowState s, ClearLayer layer) => layer switch
    {
        ClearLayer.Slide => s with { Live = null }, // LiveTheme stays: the background does not jump.
        ClearLayer.LowerThird => s with { LowerThird = null },
        ClearLayer.Announcement => s with { Announcement = null },
        ClearLayer.Message => s with { Message = null },
        ClearLayer.All => s with { Live = null, LiveTheme = null, LiveThemeId = null, LowerThird = null, Announcement = null, Message = null, Logo = false },
        _ => s,
    };

    private bool TryItem(string itemId, out int ordinal)
    {
        ordinal = -1;
        return _service is not null && itemId is not null && _ordinals.TryGetValue(itemId, out ordinal);
    }

    private Outcome SectionJumpHandler(SectionJump j)
    {
        // The item shown in the grid (selected) wins over the live item behind it: the operator sees section
        // buttons of the grid, and jumping makes that item live. Without a selection the live item is used.
        int ord = -1;
        if (_state.SelectedItemId is not null && _ordinals.TryGetValue(_state.SelectedItemId, out int s))
        {
            ord = s;
        }
        else if (_cursorItem is not null && _ordinals.TryGetValue(_cursorItem, out int c))
        {
            ord = c;
        }

        if (ord < 0)
        {
            return No(CommandStatus.NotFound, "No item to jump in.");
        }

        IReadOnlyList<Slide> slides = _service!.Items[ord].Slides;
        for (int i = 0; i < slides.Count; i++)
        {
            Slide sl = slides[i];
            if (sl.Section == j.Kind && (j.Number <= 0 || sl.SectionNumber == j.Number))
            {
                return GoLive(ord, i);
            }
        }

        return No(CommandStatus.NotFound, "Section not found.");
    }

    private Outcome TakePreview()
    {
        SlideRef? p = _state.Preview;
        if (p is null)
        {
            return No(CommandStatus.Invalid, "Nothing in preview.");
        }

        if (_service is not null && _ordinals.TryGetValue(p.ItemId, out int ord) && p.Index < _service.Items[ord].Slides.Count)
        {
            Outcome o = GoLive(ord, p.Index);
            return Changed(o.Candidate! with { Preview = null });
        }

        // The item was removed meanwhile: show the previewed copy, leave the navigation position alone.
        return Changed(_state with { Live = p, LiveTheme = ResolveTheme(p.ThemeId) ?? _state.LiveTheme, LiveThemeId = p.ThemeId, Preview = null, Blank = false, Logo = false });
    }

    private Outcome GoLive(int ordinal, int index)
    {
        CompiledServiceItem item = _service!.Items[ordinal];
        _cursorItem = item.ItemId;
        _cursorSlide = index;
        _cursorShown = item.Slides[index];
        _cursorUnfinished = false;
        _orphanAnchor = null;
        _orphaned = null;
        LogUsage(item);
        return Changed(_state with
        {
            Live = MakeRef(item, index),
            LiveTheme = ResolveTheme(item.ThemeId) ?? _state.LiveTheme,
            LiveThemeId = item.ThemeId,
            SelectedItemId = item.ItemId,
            Blank = false,
            Logo = false,
        });
    }

    /// <summary>The theme as it is right now, copied into the state when a slide goes live; null without a resolver.</summary>
    private Theme? ResolveTheme(long? themeId) => _themes?.Invoke(themeId);

    private static SlideRef MakeRef(CompiledServiceItem item, int index) =>
        new(item.ItemId, item.Title, item.Kind, index, item.Slides.Count, item.Slides[index], item.ThemeId);

    // ------------------------------------------------------------------ navigation targets

    private SlideRef? ComputeNextRef(string? selectedItemId, int skip = 0) =>
        NextTarget(selectedItemId, skip) is var (o, i) ? MakeRef(_service!.Items[o], i) : null;

    /// <summary>
    /// How many of the coming slides hold only lines that the stage shows already; 0 when the live slide is not where navigation
    /// stands. It compares lines, so it is also right while the live slide is still one of an earlier division.
    /// </summary>
    private int SlidesKnownOnStage(SlideRef live)
    {
        if (_cursorShown is not { Source: { } was } shown || !ReferenceEquals(live.Slide, shown) || live.ItemId != _cursorItem || !_ordinals.TryGetValue(live.ItemId, out int ord))
        {
            return 0;
        }

        int stageEnd = shown.Views?.Stage.EndLine ?? was.EndLine;
        IReadOnlyList<Slide> slides = _service!.Items[ord].Slides;
        int first = _cursorSlide + (_cursorUnfinished ? 0 : 1);
        int i = first;
        while (i < slides.Count && InSameSection(shown, slides[i]) && slides[i].Source!.EndLine <= stageEnd)
        {
            i++;
        }

        return i - first;
    }

    /// <param name="skip">Slides of the live item to pass over (0 = the very next one).</param>
    private (int Ordinal, int Index)? NextTarget(string? selectedItemId, int skip = 0)
    {
        if (_service is null || _service.Items.Count == 0)
        {
            return null;
        }

        IReadOnlyList<CompiledServiceItem> items = _service.Items;
        if (_cursorItem is null && _orphanAnchor is null)
        {
            int start = selectedItemId is not null && _ordinals.TryGetValue(selectedItemId, out int s) ? s : 0;
            int first = FirstNonEmptyFrom(start);
            return first < 0 ? null : (first, 0);
        }

        if (_cursorItem is not null)
        {
            int ord = _ordinals[_cursorItem];
            int next = _cursorSlide + (_cursorUnfinished ? 0 : 1) + skip;
            if (next < items[ord].Slides.Count)
            {
                return (ord, next);
            }

            if (_stopAtEnd)
            {
                return null;
            }

            int nxt = FirstNonEmptyFrom(ord + 1);
            return nxt < 0 ? null : (nxt, 0);
        }

        int o = FirstNonEmptyFrom(Math.Min(_orphanAnchor!.Value, items.Count));
        return o < 0 ? null : (o, 0);
    }

    private (int Ordinal, int Index)? PrevTarget()
    {
        if (_service is null || _service.Items.Count == 0)
        {
            return null;
        }

        IReadOnlyList<CompiledServiceItem> items = _service.Items;
        if (_cursorItem is not null)
        {
            int ord = _ordinals[_cursorItem];
            int effective = Math.Min(_cursorSlide, items[ord].Slides.Count);
            if (effective > 0)
            {
                return (ord, effective - 1);
            }

            if (_stopAtEnd)
            {
                return null;
            }

            int prev = LastNonEmptyBefore(ord);
            return prev < 0 ? null : (prev, items[prev].Slides.Count - 1);
        }

        if (_orphanAnchor is { } anchor)
        {
            int prev = LastNonEmptyBefore(Math.Min(anchor, items.Count));
            return prev < 0 ? null : (prev, items[prev].Slides.Count - 1);
        }

        return null;
    }

    private int FirstNonEmptyFrom(int start)
    {
        IReadOnlyList<CompiledServiceItem> items = _service!.Items;
        for (int i = Math.Max(0, start); i < items.Count; i++)
        {
            if (items[i].Slides.Count > 0)
            {
                return i;
            }
        }

        return -1;
    }

    private int LastNonEmptyBefore(int endExclusive)
    {
        IReadOnlyList<CompiledServiceItem> items = _service!.Items;
        for (int i = Math.Min(endExclusive, items.Count) - 1; i >= 0; i--)
        {
            if (items[i].Slides.Count > 0)
            {
                return i;
            }
        }

        return -1;
    }

    // ------------------------------------------------------------------ service load and update

    private Outcome LoadService(CompiledService svc, bool isUpdate)
    {
        if (svc is null)
        {
            return No(CommandStatus.Invalid, "No service.");
        }

        var newOrdinals = new Dictionary<string, int>(svc.Items.Count, StringComparer.Ordinal);
        for (int i = 0; i < svc.Items.Count; i++)
        {
            if (!newOrdinals.TryAdd(svc.Items[i].ItemId, i))
            {
                return No(CommandStatus.Invalid, "Duplicate item id in service.");
            }
        }

        bool update = isUpdate && _service is not null;
        string? selected = _state.SelectedItemId;
        SlideRef? live = _state.Live;
        if (update)
        {
            if (_cursorItem is not null && newOrdinals.TryGetValue(_cursorItem, out int same))
            {
                PlaceCursor(svc.Items[same], _cursorSlide, _cursorShown);
            }

            if (_cursorItem is not null && !newOrdinals.ContainsKey(_cursorItem))
            {
                _orphanAnchor = SurvivorAfter(_ordinals[_cursorItem], newOrdinals, svc.Items.Count);
                _orphaned = (_cursorItem, _cursorSlide, _cursorShown);
                _cursorItem = null;
            }
            else if (_cursorItem is null && _orphaned is { } back && newOrdinals.TryGetValue(back.Item, out int again))
            {
                // The item that was taken out is back (Undo): carry on where it was, not at its first slide.
                PlaceCursor(svc.Items[again], back.Slide, back.Shown);
                _orphanAnchor = null;
                _orphaned = null;
            }

            if (selected is not null && !newOrdinals.ContainsKey(selected))
            {
                int pos = SurvivorAfter(_ordinals.GetValueOrDefault(selected), newOrdinals, svc.Items.Count);
                selected = svc.Items.Count == 0 ? null : svc.Items[Math.Min(pos, svc.Items.Count - 1)].ItemId;
            }
        }
        else
        {
            // Another service is opened, or this one again. The place that was reached is kept for the service that is
            // left, so that choosing another service and coming back does not move "next" to the start; what is live
            // is never touched by a load.
            (long ServiceId, string Item, int Slide, Slide? Shown, IReadOnlyList<string> After, IReadOnlyList<string> Before)? here = _service is not null && _cursorItem is not null
                ? (_service.ServiceId, _cursorItem, _cursorSlide, _cursorShown, ItemsFrom(_ordinals[_cursorItem] + 1), ItemsBefore(_ordinals[_cursorItem]))
                : _service is not null && _orphaned is { } gone
                    ? (_service.ServiceId, gone.Item, gone.Slide, gone.Shown, ItemsFrom(_orphanAnchor ?? _service.Items.Count), ItemsBefore(_orphanAnchor ?? _service.Items.Count))
                    : null;
            _left = here ?? _left;
            _cursorItem = null;
            _orphanAnchor = null;
            _orphaned = null;
            selected = svc.Items.Count == 0 ? null : svc.Items[0].ItemId;
            if (_left is { } left && left.ServiceId == svc.ServiceId && newOrdinals.TryGetValue(left.Item, out int reached))
            {
                PlaceCursor(svc.Items[reached], left.Slide, left.Shown);
                selected = left.Item;
                _left = null;
            }
            else if (_left is { } gone2 && gone2.ServiceId == svc.ServiceId)
            {
                // The item that was reached is not in the service any more (it was removed while the service was not
                // open here). The show does not start again at the top: "next" is the first item that came after it and
                // is still there, and the end of the service when nothing after it is left. Only a service that shares
                // nothing with what was left starts at its first item.
                string? follower = gone2.After.FirstOrDefault(newOrdinals.ContainsKey);
                if (follower is not null || gone2.Before.Any(newOrdinals.ContainsKey))
                {
                    _orphanAnchor = follower is null ? svc.Items.Count : newOrdinals[follower];
                    _orphaned = (gone2.Item, gone2.Slide, gone2.Shown);
                    selected = follower ?? (svc.Items.Count == 0 ? null : svc.Items[^1].ItemId);
                }

                _left = null;
            }
        }

        if (!update && svc.ServiceId != _loggedServiceId)
        {
            _logged = [];
            _loggedServiceId = svc.ServiceId;
        }
        else if (_loggedServiceId == long.MinValue)
        {
            _loggedServiceId = svc.ServiceId;
        }

        if (live is not null && live.ItemId == _cursorItem && ReferenceEquals(live.Slide, _cursorShown))
        {
            // The text on screen stays; only its place can be another one when its song was divided differently.
            int count = svc.Items[newOrdinals[_cursorItem]].Slides.Count;
            if (live.Slide.Source is not null && _cursorSlide < count && (live.Index != _cursorSlide || live.Count != count))
            {
                live = live with { Index = _cursorSlide, Count = count };
            }
        }

        _service = svc;
        _ordinals = newOrdinals;
        ServiceOutline outline = BuildOutline(svc);
        ShowState candidate = _state with
        {
            Service = outline,
            SelectedItemId = selected,
            Live = live,
            Preview = update ? MovedPreview(_state.Preview, svc, newOrdinals) : null,
        };
        return Changed(candidate);
    }

    /// <summary>
    /// Puts the cursor in an item that may have been divided differently since <paramref name="shown"/> was live (another number of
    /// lines on an output, another theme): on the last slide that has one of the shown lines. When that slide also has lines
    /// after them, it is unfinished and "next" shows it: showing a line twice is better than skipping one. The index stays as it
    /// is for other items and when the section is not at that place any more.
    /// </summary>
    private void PlaceCursor(CompiledServiceItem item, int index, Slide? shown)
    {
        _cursorItem = item.ItemId;
        _cursorSlide = index;
        _cursorShown = shown;
        _cursorUnfinished = false;
        if (shown is { Source: { } was } && LastSlide(item, shown, was.EndLine) is >= 0 and int found)
        {
            _cursorSlide = found;
            _cursorUnfinished = item.Slides[found].Source!.EndLine > was.EndLine;
        }
    }

    /// <summary>The preview after the service changed: when its song was divided differently, the slide where its first line is now.</summary>
    private static SlideRef? MovedPreview(SlideRef? preview, CompiledService service, Dictionary<string, int> ordinals)
    {
        if (preview is not { Slide.Source: { } was } || !ordinals.TryGetValue(preview.ItemId, out int ord))
        {
            return preview;
        }

        CompiledServiceItem item = service.Items[ord];
        int found = LastSlide(item, preview.Slide, was.FirstLine + 1);
        return found < 0 || (found == preview.Index && item.Slides[found].Source == was) ? preview : MakeRef(item, found);
    }

    /// <summary>The last slide in the section of <paramref name="of"/> that starts before a line; -1 when there is none.</summary>
    private static int LastSlide(CompiledServiceItem item, Slide of, int beforeLine)
    {
        int found = -1;
        for (int i = 0; i < item.Slides.Count; i++)
        {
            if (InSameSection(of, item.Slides[i]) && item.Slides[i].Source!.FirstLine < beforeLine)
            {
                found = i;
            }
        }

        return found;
    }

    private static bool InSameSection(Slide a, Slide b) =>
        a.Source is { } x && b.Source is { } y && x.SectionIndex == y.SectionIndex && a.Section == b.Section && a.SectionNumber == b.SectionNumber;

    private List<string> ItemsFrom(int ordinal) =>
        _service is null ? [] : [.. _service.Items.Skip(Math.Max(0, ordinal)).Select(i => i.ItemId)];

    private List<string> ItemsBefore(int ordinal) =>
        _service is null ? [] : [.. _service.Items.Take(Math.Max(0, ordinal)).Select(i => i.ItemId)];

    private int SurvivorAfter(int oldOrdinal, Dictionary<string, int> newOrdinals, int newCount)
    {
        IReadOnlyList<CompiledServiceItem> old = _service!.Items;
        for (int i = oldOrdinal + 1; i < old.Count; i++)
        {
            if (newOrdinals.TryGetValue(old[i].ItemId, out int n))
            {
                return n;
            }
        }

        return newCount;
    }

    private static ServiceOutline BuildOutline(CompiledService svc) =>
        new(svc.ServiceId, svc.Name, svc.Items.Select(i =>
            new OutlineItem(i.ItemId, i.Kind, i.Title, i.Slides.Count, i.Slides.Select(s => s.Label).ToArray(), i.Problem)).ToArray());

    // ------------------------------------------------------------------ usage logging

    private void LogUsage(CompiledServiceItem item)
    {
        if (_usage is null || item.SongId is not { } songId || !_logged.Add(songId))
        {
            return;
        }

        _usage.Writer.TryWrite(new SongUsage(songId, item.Title, item.CcliNumber, _service!.ServiceId, _time.GetUtcNow()));
    }

    private async Task PumpUsageAsync()
    {
        await foreach (SongUsage usage in _usage!.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                _usageSink!.SongWentLive(usage);
            }
            catch (Exception ex)
            {
                _onHandlerError?.Invoke(ex);
            }
        }
    }

    // ------------------------------------------------------------------ notification (outside the lock, ordered)

    private void Drain()
    {
        while (Interlocked.CompareExchange(ref _draining, 1, 0) == 0)
        {
            try
            {
                while (_pending.TryDequeue(out ShowState? s))
                {
                    Raise(s);
                }
            }
            finally
            {
                Volatile.Write(ref _draining, 0);
            }

            if (_pending.IsEmpty)
            {
                break;
            }
        }
    }

    private void Raise(ShowState state)
    {
        Action<ShowState>? handlers = StateChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (Delegate d in handlers.GetInvocationList())
        {
            try
            {
                ((Action<ShowState>)d)(state);
            }
            catch (Exception ex)
            {
                _onHandlerError?.Invoke(ex);
            }
        }
    }

    private sealed class Unsubscriber(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}
