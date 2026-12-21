// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Contracts;
using Pfc.Domain;
using Pfc.Show;

namespace Pfc.Server.Tests;

public sealed class MapperTests
{
    private static ShowController Loaded(CompiledService? service = null)
    {
        var c = new ShowController();
        c.Execute(new ServiceLoad(service ?? TestService.Create()), CommandOrigin.System);
        return c;
    }

    [Fact]
    public void The_outline_maps_kinds_titles_and_slide_counts()
    {
        using ShowController c = Loaded();
        var mapper = new StateMapper();

        Contracts.ServiceOutline outline = mapper.MapOutline(c.State.Service);

        Assert.Equal("Sample service", outline.Name);
        Assert.Equal([ItemKinds.Text, ItemKinds.Song, ItemKinds.Reading], outline.Items.Select(i => i.Kind).ToArray());
        Assert.Equal([1, 2, 3], outline.Items.Select(i => i.SlideCount).ToArray());
        Assert.Same(outline, mapper.MapOutline(c.State.Service)); // cached while the outline is the same instance
    }

    [Fact]
    public void Image_items_map_to_media_and_a_missing_outline_to_an_empty_one()
    {
        var service = new CompiledService(2, "Pictures", [new CompiledServiceItem("p", ServiceItemKind.Image, "Picture", null, [new Slide("Img", string.Empty, ImagePath: "x.png")])]);
        using ShowController c = Loaded(service);
        var mapper = new StateMapper();

        Assert.Equal(ItemKinds.Media, mapper.MapOutline(c.State.Service).Items[0].Kind);
        Assert.Empty(mapper.MapOutline(null).Items);
    }

    [Fact]
    public void Live_state_has_the_live_slide_all_slides_of_the_item_and_the_next_slide()
    {
        using ShowController c = Loaded();
        c.Execute(new SlideGoto("item-2", 0), CommandOrigin.Operator);

        LiveState live = StateMapper.MapLive(c.State, c.Service);

        Assert.Equal("item-2", live.ItemId);
        Assert.Equal("Sample song", live.ItemTitle);
        Assert.Equal(0, live.SlideIndex);
        Assert.Equal("V1", live.Label);
        Assert.Equal("First line of the slide\nSecond line of the slide", live.Text);
        Assert.Equal([new SlideInfo(0, "V1", "First line of the slide\nSecond line of the slide"), new SlideInfo(1, "Chorus", "Placeholder chorus line")], live.Slides);
        Assert.Equal(new NextSlideInfo("item-2", 1, "Chorus", "Placeholder chorus line"), live.Next);
        Assert.False(live.Blank);
    }

    [Fact]
    public void Nothing_live_gives_an_empty_slide_list_and_the_flags()
    {
        using ShowController c = Loaded();
        c.Execute(new OutputBlank(true), CommandOrigin.Operator);
        c.Execute(new OutputLogo(true), CommandOrigin.Operator);

        LiveState live = StateMapper.MapLive(c.State, c.Service);

        Assert.Null(live.ItemId);
        Assert.Empty(live.Slides);
        Assert.True(live.Blank);
        Assert.True(live.Logo);
    }

    [Fact]
    public void The_live_slide_is_still_described_when_its_item_was_removed_from_the_service()
    {
        using ShowController c = Loaded();
        c.Execute(new SlideGoto("item-3", 1), CommandOrigin.Operator);
        CompiledService s0 = TestService.Create();
        c.Execute(new ServiceUpdate(s0 with { Items = [s0.Items[0]] }), CommandOrigin.Operator);

        LiveState live = StateMapper.MapLive(c.State, c.Service);

        Assert.Equal("item-3", live.ItemId);
        Assert.Equal(new SlideInfo(1, "R2", "Placeholder verse two"), Assert.Single(live.Slides));
    }

    [Fact]
    public void Same_compares_structurally()
    {
        using ShowController c = Loaded();
        c.Execute(new SlideGoto("item-2", 0), CommandOrigin.Operator);
        LiveState a = StateMapper.MapLive(c.State, c.Service);
        LiveState b = StateMapper.MapLive(c.State, c.Service);
        c.Execute(new SlideNext(), CommandOrigin.Operator);

        Assert.True(StateMapper.Same(a, b));
        Assert.False(StateMapper.Same(a, StateMapper.MapLive(c.State, c.Service)));
    }
}

public sealed class AdvertiserTests
{
    [Fact]
    public async Task The_mdns_advertiser_starts_and_stops_without_throwing_even_without_multicast()
    {
        using var advertiser = new MdnsServiceAdvertiser();
        await using var f = await ServerFixture.StartAsync(o => o.Advertiser = advertiser);

        Assert.NotNull(f.Server.Endpoint);
        advertiser.Withdraw();
        advertiser.Withdraw(); // idempotent
    }

    [Fact]
    public async Task The_server_hands_the_bound_address_port_and_spki_to_the_advertiser()
    {
        var recorder = new RecordingAdvertiser();
        await using (var f = await ServerFixture.StartAsync(o => o.Advertiser = recorder))
        {
            ServiceAdvertisement ad = Assert.IsType<ServiceAdvertisement>(recorder.Advertised);
            Assert.Equal("Test server", ad.InstanceName);
            Assert.Equal(System.Net.IPAddress.Loopback, ad.Address);
            Assert.Equal(f.Server.Endpoint!.Port, ad.Port);
            Assert.Equal(f.Spki, ad.SpkiHash);
        }

        Assert.True(recorder.Withdrawn);
    }

    private sealed class RecordingAdvertiser : IServiceAdvertiser
    {
        public ServiceAdvertisement? Advertised { get; private set; }
        public bool Withdrawn { get; private set; }
        public void Advertise(ServiceAdvertisement advertisement) => Advertised = advertisement;
        public void Withdraw() => Withdrawn = true;
        public void Dispose()
        {
        }
    }
}
