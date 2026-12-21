// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Contracts;

namespace Pfc.Remote.Core.Tests;

public sealed class ReducerTests
{
    private static LiveState Live(int slide, string text = "t") =>
        new("item-1", "Item", slide, $"S{slide}", text, null, [], false, false);

    private static ServiceOutline Outline(params string[] titles) =>
        new("svc", "Service", titles.Select((t, i) => new ServiceItemInfo($"i{i}", ItemKinds.Text, t, 1)).ToArray());

    private static RemoteState Synced(long seq = 10) =>
        RemoteStateReducer.Apply(RemoteState.Initial, new SnapshotMessage(seq, Outline("A"), Live(0))).State;

    [Fact]
    public void A_snapshot_replaces_everything_and_connects()
    {
        RemoteState s = RemoteStateReducer.Apply(RemoteState.Initial, new SnapshotMessage(5, Outline("A", "B"), Live(1))).State;

        Assert.Equal(ConnectionStatus.Connected, s.Status);
        Assert.True(s.Synced);
        Assert.Equal(5, s.Seq);
        Assert.Equal(2, s.Service!.Items.Count);
        Assert.Equal(1, s.Live!.SlideIndex);
    }

    [Fact]
    public void The_next_event_is_applied()
    {
        ReduceResult r = RemoteStateReducer.Apply(Synced(), new EventMessage(11, Live(1)));

        Assert.False(r.NeedSnapshot);
        Assert.Equal(11, r.State.Seq);
        Assert.Equal(1, r.State.Live!.SlideIndex);
    }

    [Fact]
    public void A_duplicate_or_old_event_is_ignored()
    {
        RemoteState s = Synced();
        RemoteState after = RemoteStateReducer.Apply(s, new EventMessage(11, Live(1))).State;

        ReduceResult dup = RemoteStateReducer.Apply(after, new EventMessage(11, Live(7, "other")));
        ReduceResult old = RemoteStateReducer.Apply(after, new EventMessage(9, Live(8, "older")));

        Assert.Same(after, dup.State);
        Assert.Same(after, old.State);
        Assert.False(dup.NeedSnapshot || old.NeedSnapshot);
    }

    [Fact]
    public void A_gap_asks_for_a_snapshot_and_ignores_events_until_it_arrives()
    {
        RemoteState s = Synced();

        ReduceResult gap = RemoteStateReducer.Apply(s, new EventMessage(13, Live(3)));
        Assert.True(gap.NeedSnapshot);
        Assert.True(gap.State.AwaitingSnapshot);
        Assert.Equal(10, gap.State.Seq); // not applied

        ReduceResult during = RemoteStateReducer.Apply(gap.State, new EventMessage(14, Live(4)));
        Assert.False(during.NeedSnapshot);
        Assert.Equal(10, during.State.Seq);

        RemoteState healed = RemoteStateReducer.Apply(during.State, new SnapshotMessage(14, Outline("A"), Live(4))).State;
        Assert.False(healed.AwaitingSnapshot);
        Assert.Equal(14, healed.Seq);
        Assert.Equal(15, RemoteStateReducer.Apply(healed, new EventMessage(15, Live(5))).State.Seq);
    }

    [Fact]
    public void A_late_snapshot_older_than_the_state_is_ignored_unless_one_was_requested()
    {
        RemoteState s = RemoteStateReducer.Apply(Synced(), new EventMessage(11, Live(1))).State;

        RemoteState ignored = RemoteStateReducer.Apply(s, new SnapshotMessage(10, Outline("old"), Live(0))).State;
        Assert.Same(s, ignored);

        RemoteState awaiting = s with { AwaitingSnapshot = true };
        RemoteState taken = RemoteStateReducer.Apply(awaiting, new SnapshotMessage(10, Outline("old"), Live(0))).State;
        Assert.Equal(10, taken.Seq);
    }

    [Fact]
    public void The_outline_changes_with_service_changed_and_keeps_the_live_state()
    {
        RemoteState s = Synced();

        RemoteState next = RemoteStateReducer.Apply(s, new ServiceChangedMessage(11, Outline("A", "B", "C"))).State;

        Assert.Equal(3, next.Service!.Items.Count);
        Assert.Same(s.Live, next.Live);
        Assert.Equal(11, next.Seq);
    }

    [Fact]
    public void Events_before_the_first_snapshot_are_ignored()
    {
        ReduceResult r = RemoteStateReducer.Apply(RemoteState.Initial, new EventMessage(1, Live(0)));

        Assert.Same(RemoteState.Initial, r.State);
        Assert.False(r.NeedSnapshot);
    }

    [Fact]
    public void Welcome_sets_role_and_clients_are_recorded()
    {
        RemoteState s = RemoteStateReducer.Apply(RemoteState.Initial, new WelcomeMessage(1, "Hall", Roles.StageViewer, "d1")).State;
        s = RemoteStateReducer.Apply(s, new ClientsMessage([new ConnectedClient("A", Roles.Remote), new ConnectedClient("B", Roles.Operator)])).State;

        Assert.Equal(Roles.StageViewer, s.Role);
        Assert.True(s.IsReadOnly);
        Assert.Equal(2, s.Clients.Count);
    }

    [Fact]
    public void CanControl_needs_a_synced_connection_and_a_navigating_role()
    {
        RemoteState connected = Synced() with { Role = Roles.Remote };
        Assert.True(connected.CanControl);
        Assert.False((connected with { Role = Roles.StageViewer }).CanControl);
        Assert.False((connected with { Status = ConnectionStatus.Reconnecting }).CanControl);
        Assert.False((connected with { Synced = false }).CanControl);
    }
}
