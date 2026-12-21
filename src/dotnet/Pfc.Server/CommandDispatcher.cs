// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Contracts;
using Pfc.Show;

namespace Pfc.Server;

/// <summary>
/// Translates contract commands into <see cref="ShowCommand"/>s and runs them through
/// <see cref="ShowController.Execute"/> (boundary rule G-6: nothing bypasses it). Also applies the role check and the
/// idempotency memory.
/// </summary>
internal sealed class CommandDispatcher
{
    public const int IdempotencyCapacity = 64;
    public static readonly TimeSpan IdempotencyWindow = TimeSpan.FromSeconds(60);
    private const int MaxRequestIdLength = 64;

    private readonly ShowController _show;
    private readonly TimeProvider _time;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, RequestMemory> _memory = new(StringComparer.Ordinal);

    public CommandDispatcher(ShowController show, TimeProvider time)
    {
        _show = show;
        _time = time;
    }

    /// <summary>Forgets the idempotency memory of a device (revoked).</summary>
    public void Forget(string deviceId) => _memory.TryRemove(deviceId, out _);

    /// <summary>
    /// Handles a navigation or output command (not <c>ping</c> and <c>snapshot.request</c>, which the connection answers).
    /// A repeated request id within the window returns the stored result without executing again.
    /// </summary>
    public ResultMessage Dispatch(string deviceId, string role, CommandMessage command, CommandOrigin origin)
    {
        string requestId = command.RequestId ?? string.Empty;
        if (requestId.Length is 0 or > MaxRequestIdLength)
        {
            return Error(string.Empty, ErrorCodes.Invalid);
        }

        RequestMemory memory = _memory.GetOrAdd(deviceId, static _ => new RequestMemory());
        lock (memory)
        {
            DateTimeOffset now = _time.GetUtcNow();
            if (memory.TryGet(requestId, now, out ResultMessage? stored))
            {
                return stored;
            }

            ResultMessage result = Run(role, command, origin, requestId);
            memory.Add(requestId, result, now);
            return result;
        }
    }

    /// <summary>True when <paramref name="role"/> may issue <paramref name="commandName"/>.</summary>
    public static bool IsAllowed(string role, string commandName) => commandName switch
    {
        CommandNames.Ping or CommandNames.SnapshotRequest => Roles.IsValid(role),
        CommandNames.SlideNext or CommandNames.SlidePrev or CommandNames.SlideGoto or CommandNames.ItemGoto
            or CommandNames.OutputBlank or CommandNames.OutputLogo or CommandNames.OutputClear
            => role is Roles.Remote or Roles.Operator,
        _ => false,
    };

    /// <summary>Executes a REST-style command without idempotency memory.</summary>
    public ResultMessage RunUnremembered(string role, CommandMessage command, CommandOrigin origin) =>
        Run(role, command, origin, command.RequestId ?? string.Empty);

    private ResultMessage Run(string role, CommandMessage command, CommandOrigin origin, string requestId)
    {
        if (!IsKnown(command.Name))
        {
            return Error(requestId, ErrorCodes.Invalid);
        }

        if (!IsAllowed(role, command.Name))
        {
            return Error(requestId, ErrorCodes.Forbidden);
        }

        if (!TryMap(command, out ShowCommand? show))
        {
            return Error(requestId, ErrorCodes.Invalid);
        }

        CommandResult r = _show.Execute(show, origin);
        return r.Status switch
        {
            CommandStatus.Ok or CommandStatus.Unchanged => new ResultMessage(requestId, ResultStatus.Ok, r.Seq),
            CommandStatus.Conflict => new ResultMessage(requestId, ResultStatus.Conflict, r.Seq, ErrorCodes.Conflict),
            CommandStatus.NotFound => new ResultMessage(requestId, ResultStatus.Error, r.Seq, ErrorCodes.NotFound),
            _ => new ResultMessage(requestId, ResultStatus.Error, r.Seq, ErrorCodes.Invalid),
        };
    }

    private ResultMessage Error(string requestId, string code) =>
        new(requestId, ResultStatus.Error, _show.State.Seq, code);

    private static bool IsKnown(string name) =>
        name is CommandNames.SlideNext or CommandNames.SlidePrev or CommandNames.SlideGoto or CommandNames.ItemGoto
            or CommandNames.OutputBlank or CommandNames.OutputLogo or CommandNames.OutputClear
            or CommandNames.SnapshotRequest or CommandNames.Ping;

    private static bool TryMap(CommandMessage c, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ShowCommand? show)
    {
        CommandArgs? a = c.Args;
        show = c.Name switch
        {
            CommandNames.SlideNext => new SlideNext(c.ExpectedSeq),
            CommandNames.SlidePrev => new SlidePrev(c.ExpectedSeq),
            CommandNames.SlideGoto when a is { ItemId: { Length: > 0 } item, SlideIndex: { } index } => new SlideGoto(item, index),
            CommandNames.ItemGoto when a is { ItemId: { Length: > 0 } item } => new ItemGoto(item),
            CommandNames.OutputBlank when a is { On: { } on } => new OutputBlank(on),
            CommandNames.OutputLogo when a is { On: { } on } => new OutputLogo(on),
            CommandNames.OutputClear when a?.Layer is { } layer => MapClear(layer),
            _ => null,
        };
        return show is not null;
    }

    /// <summary>
    /// Layer names of the wire contract to <see cref="ShowCommand"/>s. <c>overlay</c> is the logo overlay and therefore
    /// <see cref="OutputLogo"/> off; <c>lowerThird</c> and <c>message</c> map one to one.
    /// </summary>
    private static ShowCommand? MapClear(string layer) => layer switch
    {
        Layers.Slide => new OutputClear(ClearLayer.Slide),
        Layers.Message => new OutputClear(ClearLayer.Message),
        Layers.LowerThird => new OutputClear(ClearLayer.LowerThird),
        Layers.Overlay => new OutputLogo(false),
        Layers.All => new OutputClear(ClearLayer.All),
        _ => null,
    };

    /// <summary>Last <see cref="IdempotencyCapacity"/> results of one device, each kept for <see cref="IdempotencyWindow"/>.</summary>
    private sealed class RequestMemory
    {
        private readonly Dictionary<string, (ResultMessage Result, DateTimeOffset At, long Serial)> _items = new(StringComparer.Ordinal);
        private readonly Queue<(string Id, long Serial)> _order = new();
        private long _serial;

        public bool TryGet(string id, DateTimeOffset now, out ResultMessage result)
        {
            if (_items.TryGetValue(id, out var entry))
            {
                if (now - entry.At <= IdempotencyWindow)
                {
                    result = entry.Result;
                    return true;
                }

                _items.Remove(id);
            }

            result = null!;
            return false;
        }

        public void Add(string id, ResultMessage result, DateTimeOffset now)
        {
            long serial = ++_serial;
            _items[id] = (result, now, serial);
            _order.Enqueue((id, serial));
            while (_items.Count > IdempotencyCapacity && _order.Count > 0)
            {
                (string oldId, long oldSerial) = _order.Dequeue();
                if (_items.TryGetValue(oldId, out var e) && e.Serial == oldSerial)
                {
                    _items.Remove(oldId);
                }
            }

            // Drop queue entries of removed or replaced items so the queue cannot outgrow the capacity for long.
            while (_order.Count > IdempotencyCapacity * 2)
            {
                (string oldId, long oldSerial) = _order.Dequeue();
                if (_items.TryGetValue(oldId, out var e) && e.Serial == oldSerial)
                {
                    _items.Remove(oldId);
                }
            }
        }
    }
}
