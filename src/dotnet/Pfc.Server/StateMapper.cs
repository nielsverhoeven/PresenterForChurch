// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Contracts;
using Pfc.Domain;
using Pfc.Show;
using WireItem = Pfc.Contracts.ServiceItemInfo;
using WireOutline = Pfc.Contracts.ServiceOutline;

namespace Pfc.Server;

/// <summary>
/// The only place where <see cref="ShowState"/> becomes contract DTOs. The wire <c>seq</c> is <see cref="ShowState.Seq"/>
/// itself (see <see cref="RemoteServer"/>), so a mapped state never needs a server-side counter.
/// </summary>
internal sealed class StateMapper
{
    // The outline DTO only changes when ShowController swaps the outline (load/update), which is a new reference.
    private (Pfc.Show.ServiceOutline Source, WireOutline Dto)? _outlineCache;

    /// <summary>Maps the service outline; reuses the DTO while the source outline is the same instance.</summary>
    public WireOutline MapOutline(Pfc.Show.ServiceOutline? source)
    {
        if (source is null)
        {
            return new WireOutline(string.Empty, string.Empty, []);
        }

        (Pfc.Show.ServiceOutline Source, WireOutline Dto)? cached = _outlineCache;
        if (cached is { } c && ReferenceEquals(c.Source, source))
        {
            return c.Dto;
        }

        WireOutline dto = new(
            source.ServiceId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            source.Name,
            source.Items.Select(i => new WireItem(i.ItemId, Kind(i.Kind), i.Title, i.SlideCount)).ToArray());
        _outlineCache = (source, dto);
        return dto;
    }

    /// <summary>Maps the live part of a state. <paramref name="service"/> supplies the slides of the live item.</summary>
    public static LiveState MapLive(ShowState state, CompiledService? service)
    {
        ArgumentNullException.ThrowIfNull(state);
        SlideRef? live = state.Live;
        NextSlideInfo? next = state.Next is { } n ? new NextSlideInfo(n.ItemId, n.Index, n.Label, n.Text) : null;
        IReadOnlyList<SlideInfo> slides = [];
        if (live is not null)
        {
            CompiledServiceItem? item = service?.Items.FirstOrDefault(i => i.ItemId == live.ItemId);
            slides = item is not null
                ? item.Slides.Select((s, i) => new SlideInfo(i, s.Label, s.Text)).ToArray()
                : [new SlideInfo(live.Index, live.Label, live.Text)];
        }

        return new LiveState(
            live?.ItemId,
            live?.ItemTitle,
            live?.Index ?? 0,
            live?.Label,
            live?.Text,
            next,
            slides,
            state.Blank,
            state.Logo);
    }

    /// <summary>Maps a full snapshot.</summary>
    public SnapshotMessage MapSnapshot(ShowState state, CompiledService? service) =>
        new(state.Seq, MapOutline(state.Service), MapLive(state, service));

    /// <summary>Structural equality of two live states (the DTO lists compare by reference).</summary>
    public static bool Same(LiveState a, LiveState b) =>
        a.ItemId == b.ItemId && a.ItemTitle == b.ItemTitle && a.SlideIndex == b.SlideIndex && a.Label == b.Label
        && a.Text == b.Text && a.Blank == b.Blank && a.Logo == b.Logo && Equals(a.Next, b.Next)
        && a.Slides.SequenceEqual(b.Slides);

    private static string Kind(ServiceItemKind kind) => kind switch
    {
        ServiceItemKind.Song => ItemKinds.Song,
        ServiceItemKind.BiblePassage => ItemKinds.Reading,
        ServiceItemKind.TextSlides => ItemKinds.Text,
        ServiceItemKind.Image => ItemKinds.Media,
        _ => ItemKinds.Text,
    };
}
